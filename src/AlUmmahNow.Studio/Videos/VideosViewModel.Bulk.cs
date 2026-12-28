using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>One sentence of a notice: an i18n key and its arguments.</summary>
public sealed record NoticePart(string Key, params object[] Args);

/// <summary>Web Studio's selection, bulk actions and row actions on the Videos page.</summary>
public sealed partial class VideosViewModel
{
    /// <summary>Edit runs in batches (PATCH /api/videos/bulk), so it takes this many (web's MAX_BULK_EDIT_SELECTION).</summary>
    public const int MaxEditSelection = 500;

    /// <summary>Add to playlist, Schedule and Delete take up to this many (POST /api/videos/bulk-*).</summary>
    public const int MaxOtherSelection = 50;

    private readonly Dictionary<string, StudioVideo> _matching = new(StringComparer.Ordinal);

    [ObservableProperty] private bool _selectingAll;
    [ObservableProperty] private bool _reprocessing;

    /// <summary>The notice in sentences (the page joins them); <see cref="NoticeKey"/> is the first one's key.</summary>
    [ObservableProperty] private IReadOnlyList<NoticePart> _notice = Array.Empty<NoticePart>();

    /// <summary>The environment's short-link host (alummahnow.link, or QA's): Copy link and View on site use it.</summary>
    public string ShortLinkHost { get; set; } = ShortLinks.ProdHost;

    private IStudioBulkApi? Bulk => _api as IStudioBulkApi;

    /// <summary>The channel the page is for, with the person's role on it.</summary>
    public StudioChannel? Channel => _shell.ActiveChannel;

    public bool Can(string capability) => _shell.ActiveChannel?.Can(capability) == true;

    private bool FeatureOn(string key) => _shell.Features.IsOn(key);

    /// <summary>Bulk scheduling while features.bulkSchedule is on (hidden when off).</summary>
    public bool BulkScheduleOn => FeatureOn(UserFeatures.BulkSchedule) && Can("video.schedule");

    public bool UploadOn => FeatureOn(UserFeatures.Upload);

    /// <summary>Shows a notice of one or more sentences.</summary>
    public void Notify(params NoticePart[] parts)
    {
        _notifying = true;
        try
        {
            Notice = parts;
            NoticeKey = null;
            NoticeKey = parts.Length > 0 ? parts[0].Key : null;
        }
        finally
        {
            _notifying = false;
        }
    }

    private bool _notifying;

    // A notice set by its key alone (Saved, Restored …) is one sentence: an earlier one of several is gone
    partial void OnNoticeKeyChanging(string? value)
    {
        if (!_notifying) Notice = Array.Empty<NoticePart>();
    }

    /// <summary>The notice as text, each sentence formatted by the page's localizer.</summary>
    public string NoticeText(Func<string, object[], string> format) =>
        Notice.Count > 0 ? string.Join(" ", Notice.Select(p => format(p.Key, p.Args))) : NoticeKey is { } k ? format(k, Array.Empty<object>()) : "";

    // ---- Selection ---------------------------------------------------------------------------------------------------

    /// <summary>Every video on this page is selected.</summary>
    public bool AllShownSelected => Items.Count > 0 && Items.All(v => _selected.Contains(v.Id));

    /// <summary>"Select all {count} matching": every page of the current filter, up to the Edit limit (until they are selected).</summary>
    public bool CanSelectAllMatching => AllShownSelected && HasMore && Can("video.edit") && _selected.Count < MaxEditSelection && _matching.Count == 0;

    /// <summary>The count on "Select all {count} matching": the status's count, at most the Edit limit.</summary>
    public int? MatchingCount => CountOf(Status) is { } n ? Math.Min(n, MaxEditSelection) : null;

    public bool OverOtherLimit => _selected.Count > MaxOtherSelection;

    /// <summary>The selected videos, in the list's order (those found by "Select all matching" after the shown ones).</summary>
    public IReadOnlyList<StudioVideo> SelectedVideos
    {
        get
        {
            var known = Items.Concat(_matching.Values).GroupBy(v => v.Id).Select(g => g.First()).ToList();
            return known.Where(v => _selected.Contains(v.Id)).ToList();
        }
    }

    /// <summary>Reads every page of the current filter after the ones shown and selects them all (up to 500).</summary>
    public Task SelectAllMatchingAsync() => SelectMatchingAsync(suggestions: false);

    /// <summary>"Select all with suggestions": every video of this filter with a caption title waiting (up to 500).</summary>
    public Task SelectAllWithSuggestionsAsync() => SelectMatchingAsync(suggestions: true);

    private async Task SelectMatchingAsync(bool suggestions)
    {
        if (_shell.ActiveChannel is not { } channel || SelectingAll) return;
        SelectingAll = true;
        var max = suggestions ? StudioApiClient.CaptionTitleLimit : MaxEditSelection;
        var found = new Dictionary<string, StudioVideo>(StringComparer.Ordinal);
        if (!suggestions) foreach (var v in Items) found[v.Id] = v;
        var next = suggestions ? "0" : Cursor;
        try
        {
            while (next != null && found.Count < max)
            {
                var page = await _api.ListContentAsync(new StudioContentQuery
                {
                    ChannelId = channel.Id,
                    Status = Status,
                    Text = Query,
                    Visibility = Visibility,
                    Type = Type,
                    Duration = Duration,
                    Category = CategoryFilter,
                    Language = LanguageFilter,
                    Sort = Sort,
                    HasTitleSuggestion = suggestions || TitleSuggestionFilter,
                    Cursor = next == "0" ? null : next,
                    Limit = 100,
                });
                foreach (var v in page.Items) found[v.Id] = v;
                next = page.Cursor;
            }
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("select all matching failed", ex);
            if (suggestions)
            {
                Notify(new NoticePart("studio.captionTitles.failed"));
                SelectingAll = false;
                return;
            }
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            SelectingAll = false;
            return;
        }

        var ids = found.Keys.Take(max).ToList();
        if (suggestions && ids.Count == 0) Notify(new NoticePart("studio.captionTitles.noMatches"));
        else if (suggestions && (found.Count > max || next != null)) Notify(new NoticePart("studio.captionTitles.selectionLimit", max));
        Logger.Info($"selected all matching: {ids.Count}, more {next != null}");
        foreach (var p in found) _matching[p.Key] = p.Value;
        _selected.Clear();
        foreach (var id in ids) _selected.Add(id);
        SelectingAll = false;
        OnPropertyChanged(nameof(Selected));
    }

    partial void OnSelectingAllChanged(bool value) => OnPropertyChanged(nameof(CanSelectAllMatching));

    // ---- Bulk actions ------------------------------------------------------------------------------------------------

    /// <summary>"Edit selected": the bulk edit of the selection; the list re-reads once it changed something.</summary>
    public BulkEditViewModel? CreateBulkEdit(string uiLanguage)
    {
        if (Bulk is not { } bulk || _shell.ActiveChannel is not { } channel || _selected.Count == 0) return null;
        var name = new Dictionary<string, string> { ["en"] = channel.Name, ["ar"] = channel.Name };
        return new BulkEditViewModel(bulk, channel.Id, SelectedVideos, uiLanguage, channelName: name, tags: TagsApi);
    }

    /// <summary>"Replace titles with suggestions" for the selection.</summary>
    public CaptionTitlesViewModel? CreateCaptionTitles(Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        if (Bulk is not { } bulk || _shell.ActiveChannel is not { } channel) return null;
        var vm = new CaptionTitlesViewModel(bulk, channel.Id, _selected.ToList(), delay);
        vm.Finished += (_, _) =>
        {
            _selected.Clear();
            _ = LoadAsync();
        };
        return vm;
    }

    /// <summary>The channel's playlists' new one, made from the bulk edit's picker.</summary>
    public async Task<StudioPlaylist?> CreatePlaylistAsync(string title)
    {
        if (_shell.ActiveChannel is not { } channel || title.Trim().Length == 0) return null;
        try
        {
            return await _api.CreatePlaylistAsync(channel.Id, title.Trim(), false);
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.saveFailed"))
        {
            return null;
        }
    }

    /// <summary>Bulk Schedule: the first selected video at <paramref name="start"/>, then one every <paramref name="intervalMinutes"/>.</summary>
    public async Task<bool> BulkScheduleAsync(DateTimeOffset start, int intervalMinutes, string timeZone)
    {
        if (Bulk is not { } bulk || _shell.ActiveChannel is not { } channel || _selected.Count == 0) return false;
        try
        {
            var summary = await bulk.BulkScheduleAsync(channel.Id, SelectedVideos.Select(v => v.Id).ToList(), start, intervalMinutes, timeZone);
            if (summary.Failed > 0) Notify(new NoticePart("studio.videos.bulk.partialDone", summary.Succeeded, summary.Failed));
            else Notify(new NoticePart("studio.videos.bulk.done", summary.Succeeded));
            await LoadAsync();
            return true;
        }
        catch (StudioApiException terms) when (terms.Code == "terms_required")
        {
            ErrorKey = "studio.terms.required";
            return false;
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.actionFailed"))
        {
            return false;
        }
    }

    // ---- Row actions -------------------------------------------------------------------------------------------------

    /// <summary>The row's actions, in web's order.</summary>
    public IReadOnlyList<RowAction> ActionsFor(StudioVideo v) =>
        _shell.ActiveChannel is { } channel ? RowActions.For(v, channel, UploadOn) : Array.Empty<RowAction>();

    public string? WatchLink(StudioVideo v, string language) => VideoLinks.Watch(v.Id, ShortLinkHost, language);

    public string? AnalyticsLink(StudioVideo v, string language) =>
        _shell.ActiveChannel is { } channel ? VideoLinks.Analytics(v.Id, channel.Id, ShortLinkHost, language) : null;

    public Task<bool> PublishNowAsync(string videoId) =>
        RowAsync(videoId, (b, c) => b.PublishNowAsync(c, videoId), "studio.videos.done.published");

    public Task<bool> CancelScheduleAsync(string videoId) =>
        RowAsync(videoId, (b, c) => b.CancelScheduleAsync(c, videoId), "studio.videos.done.scheduleCancelled");

    public Task<bool> RescheduleAsync(string videoId, DateTimeOffset at, string timeZone) =>
        RowAsync(videoId, (b, c) => b.RescheduleAsync(c, videoId, at, timeZone), "studio.videos.done.scheduled");

    /// <summary>Schedule (a draft, or a private published video).</summary>
    public Task<bool> ScheduleAsync(string videoId, DateTimeOffset at, string timeZone) =>
        RowAsync(videoId, (_, c) => _api.ScheduleAsync(c, videoId, at, timeZone), "studio.videos.done.scheduled");

    /// <summary>Not approved: "Check again after editing".</summary>
    public Task<bool> ResubmitAsync(string videoId) =>
        RowAsync(videoId, (b, c) => b.ResubmitReviewAsync(c, videoId), "studio.videos.review.resubmitted", "studio.videos.review.resubmitFailed");

    /// <summary>Not approved: the one appeal.</summary>
    public Task<bool> AppealAsync(string videoId, string message) =>
        RowAsync(videoId, (b, c) => b.AppealReviewAsync(c, videoId, message.Trim()), "studio.videos.review.sent", "studio.videos.review.appealFailed");

    private async Task<bool> RowAsync(string videoId, Func<IStudioBulkApi, string, Task> work, string done, string failed = "studio.videos.actionFailed")
    {
        if (Bulk is not { } bulk || _shell.ActiveChannel is not { } channel) return false;
        try
        {
            await work(bulk, channel.Id);
            Logger.Info($"row action done: {done}");
            Notify(new NoticePart(done));
            await LoadAsync();
            return true;
        }
        catch (StudioApiException terms) when (terms.Code == "terms_required")
        {
            ErrorKey = "studio.terms.required";
            return false;
        }
        catch (StudioApiException ex) when (!ex.HidesFeature && ex.Status is not null and not 403)
        {
            Logger.Warn("row action failed", ex);
            ErrorKey = failed;
            return false;
        }
        catch (Exception ex) when (Handle(ex, failed))
        {
            return false;
        }
    }

    /// <summary>"Process again" one video, or (null) "Process all failed again", every page; the notice says what happened.</summary>
    public async Task ReprocessAsync(string? videoId = null)
    {
        if (Bulk is not { } bulk || _shell.ActiveChannel is not { } channel || Reprocessing) return;
        Reprocessing = true;
        Notify(new NoticePart("studio.videos.reprocess.queueing"));
        var outcomes = new List<string>();
        try
        {
            string? cursor = null;
            do
            {
                var page = await bulk.ReprocessAsync(channel.Id, videoId, cursor);
                outcomes.AddRange(page.Results.Select(r => r.Value));
                cursor = page.Cursor;
            }
            while (videoId == null && cursor != null);
            Notify(ReprocessNotice(outcomes, videoId == null).ToArray());
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("reprocess failed", ex);
            var parts = outcomes.Count > 0 ? ReprocessNotice(outcomes, videoId == null) : new List<NoticePart>();
            parts.Add(new NoticePart(ex.Status == 403 ? "studio.videos.reprocess.forbidden" : "studio.videos.reprocess.unavailable"));
            Notify(parts.ToArray());
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.reprocess.unavailable"))
        {
        }
        finally
        {
            Reprocessing = false;
            _ = LoadAsync();
        }
    }

    /// <summary>Web's reprocessNotice: how many were queued, then each other outcome once.</summary>
    public static List<NoticePart> ReprocessNotice(IReadOnlyCollection<string> outcomes, bool bulk)
    {
        var parts = new List<NoticePart>();
        var queued = outcomes.Count(o => o == "queued");
        if (queued > 0) parts.Add(bulk ? new NoticePart("studio.videos.reprocess.bulkQueued", queued) : new NoticePart("studio.videos.reprocess.queued"));
        foreach (var outcome in new[] { "team_review", "cooldown", "upload_again", "unavailable" })
        {
            if (outcomes.Contains(outcome)) parts.Add(new NoticePart("studio.videos.reprocess." + outcome));
        }

        if (parts.Count == 0) parts.Add(new NoticePart("studio.videos.reprocess.noEligible"));
        return parts;
    }

    /// <summary>"Process all failed again" shows on the Failed list when one can be, or more may be on later pages.</summary>
    public bool CanReprocessAll => !ShowingDeleted && Status == StudioContentStatus.Failed && Can("video.upload")
        && (Items.Any(v => v.FailureRecovery == "process_again") || HasMore || (IsFiltered && CountOf(StudioContentStatus.Failed) > 0));

    /// <summary>The reason a failed video failed, as an i18n key (processing failures only).</summary>
    public static string? FailureKey(StudioVideo v) =>
        v.StudioStatus == StudioContentStatus.Failed && v.FailureReason is { Length: > 0 } r ? "studio.videos.reprocess.reasons." + r : null;
}
