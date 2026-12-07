using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// Web Studio's "Replace titles with suggestions" (BulkCaptionTitleDialog.tsx): preview the current and suggested
/// titles, choose which to replace (a hand-set title only when ticked), confirm, follow the job's progress, then undo a
/// video's replacement or retry what failed.
/// </summary>
public sealed partial class CaptionTitlesViewModel : ObservableObject
{
    /// <summary>Rows per page of the preview and the results.</summary>
    public const int PageSize = 16;

    private static readonly Logger Logger = Log.For("caption-titles");

    private readonly IStudioBulkApi _api;
    private readonly string _channelId;
    private readonly IReadOnlyList<string> _ids;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<string> _newOperationId;
    private string _operationId;
    private (string JobId, string OperationId)? _retryOperation;
    private readonly HashSet<string> _checked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _undone = new(StringComparer.Ordinal);
    private CancellationTokenSource? _poll;

    [ObservableProperty] private IReadOnlyList<CaptionTitlePreview>? _preview;
    [ObservableProperty] private CaptionTitleJob? _job;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private int _page;

    /// <summary>"failed" (Could not complete the request) or "title_changed" (The title changed after replacement).</summary>
    [ObservableProperty] private string? _error;

    public CaptionTitlesViewModel(IStudioBulkApi api, string channelId, IReadOnlyList<string> ids, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<string>? newOperationId = null)
    {
        _api = api;
        _channelId = channelId;
        _ids = ids;
        _delay = delay ?? Task.Delay;
        _newOperationId = newOperationId ?? (() => Guid.NewGuid().ToString());
        _operationId = _newOperationId();
    }

    /// <summary>A job already running (or done) from earlier in this session, shown again.</summary>
    public static string? LastJobId { get; set; }

    public bool IsChecked(string id) => _checked.Contains(id);

    public void SetChecked(string id, bool on)
    {
        if (on) _checked.Add(id);
        else _checked.Remove(id);
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(CanApply));
    }

    public int CheckedCount => _checked.Count;

    public IReadOnlyList<CaptionTitlePreview> Shown => Preview?.Where(p => p.Status == CaptionTitlePreviewStatus.Ready).ToList() ?? new List<CaptionTitlePreview>();

    public int Skipped => Preview?.Count(p => p.Status == CaptionTitlePreviewStatus.NoSuggestion) ?? 0;

    public int PreviewFailed => (Preview?.Count ?? 0) - Shown.Count - Skipped;

    public bool CanApply => !Busy && Preview != null && (CheckedCount > 0 || Skipped > 0 || PreviewFailed > 0);

    public bool IsRunning => Job?.IsRunning == true;

    public int Replaced => Job?.Items.Count(i => i.Status == "replaced") ?? 0;

    public int Absent => Job?.Items.Count(i => i.Status == "no_suggestion") ?? 0;

    public int Failures => (Job?.Items.Count ?? 0) - Replaced - Absent;

    public bool CanRetry => Job is { IsRunning: false } j && (j.Status is "failed" or "cancelled" || j.Items.Any(i => i.Status == "failed"));

    public bool IsUndone(string id) => _undone.Contains(id);

    public int Pages => (int)Math.Ceiling((Job != null ? Job.Items.Count : Shown.Count) / (double)PageSize);

    partial void OnPreviewChanged(IReadOnlyList<CaptionTitlePreview>? value) => Raise();

    partial void OnJobChanged(CaptionTitleJob? value) => Raise();

    partial void OnBusyChanged(bool value) => OnPropertyChanged(nameof(CanApply));

    private void Raise()
    {
        foreach (var name in new[] { nameof(Shown), nameof(Skipped), nameof(PreviewFailed), nameof(CanApply), nameof(IsRunning), nameof(Replaced), nameof(Absent), nameof(Failures), nameof(CanRetry), nameof(Pages) })
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>Reads the suggestions, in batches; every ready row without a hand-set title starts ticked.</summary>
    public async Task LoadAsync()
    {
        Error = null;
        Page = 0;
        try
        {
            var rows = await _api.PreviewCaptionTitlesAsync(_channelId, _ids);
            _checked.Clear();
            foreach (var r in rows.Where(r => r.Status == CaptionTitlePreviewStatus.Ready && !r.HandSet)) _checked.Add(r.VideoId);
            Preview = rows;
            OnPropertyChanged(nameof(CheckedCount));
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("caption title preview failed", ex);
            Error = "failed";
        }
    }

    /// <summary>Confirms: the ticked rows replace their titles (with their review digest); the others are sent to be skipped.</summary>
    public async Task ApplyAsync()
    {
        if (Preview == null || Busy) return;
        var items = Preview.SelectMany(r =>
        {
            if (r.Status != CaptionTitlePreviewStatus.Ready) return new[] { new CaptionTitleChoice(r.VideoId) };
            return _checked.Contains(r.VideoId) ? new[] { new CaptionTitleChoice(r.VideoId, r.Review, r.HandSet) } : Array.Empty<CaptionTitleChoice>();
        }).ToList();
        Busy = true;
        Error = null;
        try
        {
            var job = await _api.ApplyCaptionTitlesAsync(_channelId, _operationId, items);
            LastJobId = job.Id;
            Page = 0;
            _undone.Clear();
            Job = job;
            Logger.Info($"caption titles job {job.Id}: {items.Count} videos");
            if (job.IsRunning) _ = PollAsync();
            else Finished?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("caption title apply failed", ex);
            Error = "failed";
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Shows a job started earlier (<see cref="LastJobId"/>), following it while it runs.</summary>
    public async Task ResumeAsync(string jobId)
    {
        try
        {
            Job = await _api.CaptionTitleJobAsync(_channelId, jobId);
            if (Job.IsRunning) _ = PollAsync();
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("caption title job unavailable", ex);
            LastJobId = null;
        }
    }

    /// <summary>Re-reads the job every 1.5 seconds until it ends.</summary>
    public async Task PollAsync()
    {
        _poll?.Cancel();
        var poll = _poll = new CancellationTokenSource();
        while (!poll.IsCancellationRequested && Job is { IsRunning: true } job)
        {
            try
            {
                await _delay(TimeSpan.FromMilliseconds(1500), poll.Token);
                var fresh = await _api.CaptionTitleJobAsync(_channelId, job.Id, poll.Token);
                Job = fresh;
                Error = null;
                if (!fresh.IsRunning) Finished?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (StudioApiException ex) when (ex.Status is >= 400 and < 500)
            {
                // Gone or not allowed: asking again will not change it
                Logger.Warn("caption title status refused; stopped following", ex);
                Error = "failed";
                return;
            }
            catch (AuthRequiredException ex)
            {
                Logger.Warn("caption title status needs sign-in; stopped following", ex);
                Error = "failed";
                return;
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
            {
                Logger.Warn("caption title status failed", ex);
                Error = "failed";
            }
        }
    }

    /// <summary>Stops following the job (the dialog closed); the job itself goes on.</summary>
    public void Close() => _poll?.Cancel();

    /// <summary>The job finished: the list re-reads its titles.</summary>
    public event EventHandler? Finished;

    public async Task RetryAsync()
    {
        if (Job is not { } job || Busy) return;
        if (_retryOperation?.JobId != job.Id) _retryOperation = (job.Id, _newOperationId());
        Busy = true;
        Error = null;
        try
        {
            var fresh = await _api.RetryCaptionTitlesAsync(_channelId, job.Id, _retryOperation.Value.OperationId);
            LastJobId = fresh.Id;
            Job = fresh;
            Page = 0;
            _retryOperation = null;
            if (fresh.IsRunning) _ = PollAsync();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("caption title retry failed", ex);
            Error = "failed";
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Puts one video's previous title back.</summary>
    public async Task UndoAsync(string videoId)
    {
        if (Job is not { } job || Busy) return;
        Busy = true;
        Error = null;
        try
        {
            await _api.UndoCaptionTitleAsync(_channelId, job.Id, videoId);
            _undone.Add(videoId);
            OnPropertyChanged(nameof(Job));
            Finished?.Invoke(this, EventArgs.Empty);
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("caption title undo failed", ex);
            Error = ex.Code == "title_changed" ? "title_changed" : "failed";
        }
        catch (Exception ex) when (ex is RateLimitedException or AuthRequiredException)
        {
            Error = "failed";
        }
        finally
        {
            Busy = false;
        }
    }
}
