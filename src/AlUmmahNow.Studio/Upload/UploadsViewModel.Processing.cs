using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Upload;

/// <summary>What became of an uploaded video.</summary>
public enum UploadOutcome { Ready, Failed, Deleted }

/// <summary>An uploaded video is followed until it is processed, and its row opens its editor.</summary>
public sealed partial class UploadsViewModel : IRefreshable
{
    /// <summary>So many videos are asked about in one go; the others in the next one.</summary>
    internal const int AskedAtOnce = 10;

    /// <summary>By upload; one that is not here is still being processed.</summary>
    private readonly Dictionary<string, UploadOutcome> _outcomes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _askedInRound = new(StringComparer.Ordinal);
    private int _round;
    private bool _isAsking;

    /// <summary>An upload is done, or its video's processing ended: lists that show the channel's videos are out of date.</summary>
    public event EventHandler? VideosChanged;

    /// <summary>Opens the editor of a video of this account.</summary>
    public Func<string, Task>? OpenEditor { get; set; }

    bool IRefreshable.IsBusy => _isAsking;

    bool IRefreshable.IsProcessing => Items.Any(i => IsFollowed(i) && !_outcomes.ContainsKey(i.Id));

    /// <summary>Asks how the uploaded videos are doing. One that failed or was deleted is asked about too: both can be undone.</summary>
    async Task<bool> IRefreshable.RefreshAsync()
    {
        if (_isAsking) return true;
        _isAsking = true;
        try
        {
            _round++;
            var rows = Items.Where(i => IsFollowed(i) && _outcomes.GetValueOrDefault(i.Id, UploadOutcome.Failed) != UploadOutcome.Ready)
                .OrderBy(i => _askedInRound.GetValueOrDefault(i.Id)).Take(AskedAtOnce).ToList();
            foreach (var row in rows)
            {
                _askedInRound[row.Id] = _round;
                if (!await AskAsync(row)) break;
            }
        }
        finally
        {
            _isAsking = false;
        }

        return true;
    }

    /// <summary>"Edit video": its editor, unless the video was deleted meanwhile; then its row says so.</summary>
    public async Task EditVideoAsync(string id)
    {
        if (Items.FirstOrDefault(i => i.Id == id) is not { VideoId: { } videoId } row) return;
        if (IsFollowed(row)) await AskAsync(row);
        if (_outcomes.TryGetValue(id, out var outcome) && outcome == UploadOutcome.Deleted) return;
        if (OpenEditor is { } open) await open(videoId);
    }

    private bool CanEditVideo(UploadSnapshot item) =>
        item is { Phase: UploadPhase.Done, VideoId: not null } && _shell.ActiveChannel?.Can("video.edit") != false;

    private bool IsFollowed(UploadSnapshot item)
    {
#if DEMO_HOOKS
        // A simulated upload makes no video
        if (DemoQueue != null) return false;
#endif
        return item is { Phase: UploadPhase.Done, VideoId: not null } && !IsExistingDubRow(item.Id);
    }

    /// <returns>False when nothing can be asked now.</returns>
    private async Task<bool> AskAsync(UploadSnapshot row)
    {
        if (_service is not { } service || _shell.ActiveChannel is not { } channel) return false;
        UploadOutcome? outcome;
        try
        {
            outcome = (await _api.GetVideoAsync(channel.Id, row.VideoId!)).Status switch
            {
                StudioVideoStatus.Ready => UploadOutcome.Ready,
                StudioVideoStatus.Failed => UploadOutcome.Failed,
                _ => null,
            };
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (StudioApiException ex) when (ex is { Status: 404, HidesFeature: false })
        {
            outcome = UploadOutcome.Deleted;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            // Its row stays as it is until the next time
            Logger.Info("an uploaded video could not be asked about: " + ex.Message);
            return false;
        }

        // Another account's uploads are shown now, or this one was removed or goes on in the same video again
        if (service != _service || !Items.Any(i => i.Id == row.Id && i.Phase == UploadPhase.Done)) return true;
        UploadOutcome? before = _outcomes.TryGetValue(row.Id, out var known) ? known : null;
        if (before == outcome) return true;
        if (outcome is { } now) _outcomes[row.Id] = now;
        else _outcomes.Remove(row.Id);
        Interlocked.Exchange(ref _dirty, 1);
        VideosChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

#if DEMO_HOOKS
    /// <summary>What became of a simulated upload's video.</summary>
    internal void DemoOutcome(string uploadId, UploadOutcome outcome)
    {
        _outcomes[uploadId] = outcome;
        Interlocked.Exchange(ref _dirty, 1);
    }
#endif
}
