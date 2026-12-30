using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Videos;

/// <summary>The list read again behind what it shows: no blank page, and every page, the selection and the place in it stay.</summary>
public sealed partial class VideosViewModel : IRefreshable
{
    private bool _isRefreshing;

    /// <summary>The list itself could not be read; <see cref="ErrorKey"/> can also be about an edit.</summary>
    private bool _listFailed;

    public bool IsBusy => IsLoading || _isRefreshing;

    public bool IsProcessing => CountOf(StudioContentStatus.Processing) > 0 || Items.Any(v => v.StudioStatus == StudioContentStatus.Processing);

    public async Task<bool> RefreshAsync()
    {
        if (IsBusy || _shell.ActiveChannel is not { } channel) return true;
        _isRefreshing = true;
        try
        {
            var counts = LoadCountsAsync(keep: true);
            var isUsed = await RefreshListAsync(channel.Id, _generation);
            await LoadDeletedAsync();
            await counts;
            return isUsed;
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private async Task<bool> RefreshListAsync(string channelId, int gen)
    {
        var shown = Items;
        var fresh = new List<StudioVideo>();
        string? cursor = null;
        try
        {
            // Every page that was scrolled to
            do
            {
                var page = await _api.ListContentAsync(QueryFor(channelId, cursor));
                if (gen != _generation) return true;
                fresh.AddRange(page.Items);
                cursor = page.Cursor;
            }
            while (cursor != null && fresh.Count < shown.Count);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return true;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Info("the videos stay as they are: " + ex.Message);
            return true;
        }

        // Edited, deleted or scrolled further meanwhile: the answer is older than what is shown
        if (IsLoading || !ReferenceEquals(shown, Items)) return false;
        fresh = fresh.GroupBy(v => v.Id).Select(g => g.First()).ToList();
        if (_listFailed)
        {
            _listFailed = false;
            ErrorKey = null;
        }

        Cursor = cursor;
        if (KeepCurrent.IsSame(shown, fresh)) return true;
        // What left the list is not chosen any more; the rest of the selection stays
        var ids = fresh.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
        var left = shown.Count(v => !ids.Contains(v.Id) && _selected.Remove(v.Id));
        Items = fresh;
        if (left > 0) OnPropertyChanged(nameof(Selected));
        return true;
    }

    private StudioContentQuery QueryFor(string channelId, string? cursor) => new()
    {
        ChannelId = channelId,
        Status = Status,
        Text = Query,
        Visibility = Visibility,
        Type = Type,
        Duration = Duration,
        Category = CategoryFilter,
        Language = LanguageFilter,
        Sort = Sort,
        HasTitleSuggestion = TitleSuggestionFilter,
        Uploaded = Uploaded,
        HasDuplicates = DuplicatesFilter,
        Cursor = cursor,
    };
}
