using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Playlists;

/// <summary>
/// A playlist add the server continues as a queued job (adds over 200, as the web's BulkAddNotice follows them): its
/// progress, its end, and Retry when it failed. The server runs the job and flags a failure to admin; this only reads
/// its state every few seconds, and never adds videos itself.
/// </summary>
public sealed partial class PlaylistJobTracker : ObservableObject
{
    private static readonly Logger Logger = Log.For("studio-playlists");
    private readonly IStudioPlaylistsApi _api;
    private readonly string _channelId;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action _authRequired;
    private readonly CancellationToken _cancel;
    private Task? _follow;

    [ObservableProperty] private PlaylistAddJob _job;
    [ObservableProperty] private bool _isRetrying;
    [ObservableProperty] private bool _readFailed;

    public PlaylistJobTracker(IStudioPlaylistsApi api, string channelId, string playlistId, string title, PlaylistAddJob job,
        Func<TimeSpan, CancellationToken, Task> delay, Action authRequired, CancellationToken cancel)
    {
        _api = api;
        _channelId = channelId;
        PlaylistId = playlistId;
        Title = title;
        _job = job;
        _delay = delay;
        _authRequired = authRequired;
        _cancel = cancel;
    }

    public string PlaylistId { get; }

    /// <summary>The playlist's name, for the notice.</summary>
    public string Title { get; }

    /// <summary>Raised once the job succeeded (the playlist's videos are then read again).</summary>
    public event EventHandler? Succeeded;

    public bool IsFailed => Job.Status == "failed";

    public bool IsDone => Job.Status == "succeeded";

    public bool IsRunning => !Job.IsFinished;

    /// <summary>The line to show: in progress (how far), done, or failed (the team was told; Retry and a reference).</summary>
    public string StateKey => IsFailed ? "studio.playlists.addJobFailed" : IsDone ? "studio.playlists.addFinished" : "studio.playlists.addQueued";

    public object[] StateArgs => IsRunning ? new object[] { Math.Max(0, Job.Total - Job.Processed), Title } : new object[] { Title };

    /// <summary>"{done} of {total} done" while it runs.</summary>
    public object[] ProgressArgs => new object[] { Job.Processed, Job.Total };

    /// <summary>0–1 for a progress bar.</summary>
    public double Fraction => Job.Total <= 0 ? 0 : Math.Min(1, (double)Job.Processed / Job.Total);

    partial void OnJobChanged(PlaylistAddJob value)
    {
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StateKey));
        OnPropertyChanged(nameof(StateArgs));
        OnPropertyChanged(nameof(ProgressArgs));
        OnPropertyChanged(nameof(Fraction));
    }

    /// <summary>Reads the job's state every 3 seconds until it ends. A second call waits for the same reading.</summary>
    public Task FollowAsync()
    {
        if (_follow is { IsCompleted: false } running) return running;
        return _follow = FollowCoreAsync();
    }

    private async Task FollowCoreAsync()
    {
        try
        {
            while (!Job.IsFinished && !_cancel.IsCancellationRequested)
            {
                await _delay(TimeSpan.FromSeconds(3), _cancel);
                Job = await _api.JobAsync(_channelId, PlaylistId, Job.Id, _cancel);
                ReadFailed = false;
            }
            if (IsDone) Succeeded?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
        }
        catch (AuthRequiredException)
        {
            _authRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            // The job keeps running on the server; only its state could not be read.
            Logger.Warn("playlist job state did not load", ex);
            ReadFailed = true;
        }
    }

    /// <summary>Retry: the server runs the failed job again; then it is followed as before.</summary>
    public async Task RetryAsync()
    {
        if (!IsFailed && !ReadFailed) return;
        IsRetrying = true;
        try
        {
            if (IsFailed) Job = await _api.RetryJobAsync(_channelId, PlaylistId, Job.Id, _cancel);
            ReadFailed = false;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (AuthRequiredException)
        {
            _authRequired();
            return;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("playlist job retry failed", ex);
            ReadFailed = true;
            return;
        }
        finally
        {
            IsRetrying = false;
        }
        await FollowAsync();
    }
}
