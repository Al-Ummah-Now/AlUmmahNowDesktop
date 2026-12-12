using System.Globalization;
using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Studio;
using CoreApi = AlUmmahNow.Core;
using DuplicateJob = AlUmmahNow.CoreBridge.Duplicates.DuplicateJob;

namespace AlUmmahNow.CoreBridge.Native.Duplicates;

/// <summary>
/// <see cref="IDuplicatesApi"/> backed directly by AlUmmahNow.Core #95 (<see cref="ApiClient"/> typed duplicate bindings
/// and Core's shared <see cref="ApiClient.DuplicatePollJob"/> poller).
/// </summary>
public sealed class CoreDuplicatesApi : IDuplicatesApi, ICoreDuplicateJobPoller, ICoreDuplicateActionKeySource
{
    private readonly Func<ApiClient> _getClient;

    public CoreDuplicatesApi(Func<ApiClient> getClient) =>
        _getClient = getClient ?? throw new ArgumentNullException(nameof(getClient));

    public CoreDuplicatesApi(CoreApiTransport transport)
        : this((transport ?? throw new ArgumentNullException(nameof(transport))).Client)
    {
    }

    public string NewActionKey()
    {
        try
        {
            return AunCoreMethods.NewDuplicateActionKey();
        }
        catch (DllNotFoundException)
        {
            return Guid.NewGuid().ToString("D");
        }
    }

    public async Task<DuplicateGroupsPage> ListGroupsAsync(
        string? channelId = null,
        DuplicateConfidence? confidence = null,
        string? cursor = null,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        var query = new CoreApi.DuplicateGroupsQuery(
            ChannelId: string.IsNullOrEmpty(channelId) ? null : channelId,
            Confidence: confidence is { } c ? ToCoreConfidence(c) : null,
            Cursor: string.IsNullOrEmpty(cursor) ? null : cursor,
            Limit: ClampLimit(limit));
        var page = await CallAsync(c => c.DuplicateGroups(query), "list duplicate groups", cancellationToken).ConfigureAwait(false);
        return new DuplicateGroupsPage
        {
            Items = page.Items.Select(FromCoreGroupSummary).ToList(),
            NextCursor = page.NextCursor,
            LastScannedAt = ParseDate(page.LastScannedAt),
            ActiveJobs = page.ActiveJobs.Select(FromCoreJob).ToList(),
            CanBulkRemove = page.CanBulkRemove,
        };
    }

    public async Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default)
    {
        var group = await CallAsync(c => c.DuplicateGroup(groupId), "get duplicate group", cancellationToken).ConfigureAwait(false);
        return FromCoreGroup(group);
    }

    public async Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var group = await CallAsync(c => c.DuplicateKeep(groupId, revision, keeperId, idempotencyKey), "keep duplicate video", cancellationToken).ConfigureAwait(false);
        return FromCoreGroup(group);
    }

    public async Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        await CallAsync(c => c.DuplicateDismiss(groupId, revision, idempotencyKey), "dismiss duplicate group", cancellationToken).ConfigureAwait(false);
    }

    public async Task<DuplicateJob> RemoveGroupAsync(
        string groupId,
        string revision,
        string keeperId,
        IReadOnlyList<string> removeIds,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var job = await CallAsync(
            c => c.DuplicateRemove(groupId, revision, keeperId, removeIds.ToArray(), idempotencyKey),
            "remove duplicate videos",
            cancellationToken).ConfigureAwait(false);
        return FromCoreJob(job);
    }

    public async Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var preview = await CallAsync(
            c => c.DuplicateBulkPreview(string.IsNullOrEmpty(channelId) ? null : channelId, idempotencyKey),
            "preview bulk duplicate removal",
            cancellationToken).ConfigureAwait(false);
        return new DuplicateBulkPreview
        {
            PreviewId = preview.PreviewId,
            GroupCount = ClampInt(preview.GroupCount),
            VideoCount = ClampInt(preview.VideoCount),
            ExpiresAt = ParseDate(preview.ExpiresAt),
        };
    }

    public async Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var job = await CallAsync(c => c.DuplicateBulkRemove(previewId, idempotencyKey), "bulk remove duplicates", cancellationToken).ConfigureAwait(false);
        return FromCoreJob(job);
    }

    public async Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var job = await CallAsync(
            c => c.DuplicateScan(string.IsNullOrEmpty(channelId) ? null : channelId, idempotencyKey),
            "scan duplicates",
            cancellationToken).ConfigureAwait(false);
        return FromCoreJob(job);
    }

    public async Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
    {
        var job = await CallAsync(c => c.DuplicateJob(jobId), "get duplicate job", cancellationToken).ConfigureAwait(false);
        return FromCoreJob(job);
    }

    public async Task<DuplicateJob> PollJobAsync(DuplicateJob initial, CancellationToken cancellationToken = default)
    {
        var job = await CallAsync(c => c.DuplicatePollJob(ToCoreJob(initial)), "poll duplicate job", cancellationToken).ConfigureAwait(false);
        return FromCoreJob(job);
    }

    public async Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
    {
        var query = new CoreApi.DuplicatePageQuery(string.IsNullOrEmpty(cursor) ? null : cursor, ClampLimit(limit));
        var page = await CallAsync(
            c => c.DuplicateTrash(string.IsNullOrEmpty(channelId) ? null : channelId, query),
            "list duplicate trash",
            cancellationToken).ConfigureAwait(false);
        return new DuplicateTrashPage
        {
            Items = page.Items.Select(FromCoreTrashItem).ToList(),
            NextCursor = page.NextCursor,
            ActiveJobs = page.ActiveJobs.Select(FromCoreJob).ToList(),
        };
    }

    public async Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        var job = await CallAsync(c => c.DuplicateRestore(videoId, idempotencyKey), "restore trashed video", cancellationToken).ConfigureAwait(false);
        return FromCoreJob(job);
    }

    public async Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(
        DuplicatePlaylistCollectionType collectionType,
        string collectionId,
        string? cursor = null,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        var query = new CoreApi.DuplicatePageQuery(string.IsNullOrEmpty(cursor) ? null : cursor, ClampLimit(limit));
        var page = await CallAsync(
            c => c.DuplicatePlaylistEntries(ToCoreCollectionType(collectionType), collectionId, query),
            "list playlist duplicates",
            cancellationToken).ConfigureAwait(false);
        return new DuplicatePlaylistEntriesPage
        {
            Items = page.Items.Select(FromCorePlaylistGroup).ToList(),
            Revision = page.Revision,
            NextCursor = page.NextCursor,
            ActiveJobs = page.ActiveJobs.Select(FromCoreJob).ToList(),
        };
    }

    public async Task<DuplicateJob> RemovePlaylistEntriesAsync(
        DuplicatePlaylistCollectionType collectionType,
        string collectionId,
        string revision,
        IReadOnlyList<DuplicatePlaylistRemoveGroup> groups,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var coreGroups = groups
            .Select(g => new CoreApi.PlaylistRemoval(g.VideoId, g.KeeperEntryId, g.RemoveEntryIds.ToArray()))
            .ToArray();
        var job = await CallAsync(
            c => c.DuplicatePlaylistRemove(ToCoreCollectionType(collectionType), collectionId, revision, coreGroups, idempotencyKey),
            "remove playlist duplicates",
            cancellationToken).ConfigureAwait(false);
        return FromCoreJob(job);
    }

    private async Task<T> CallAsync<T>(Func<ApiClient, Task<T>> action, string what, CancellationToken cancellationToken)
    {
        var client = _getClient();
        try
        {
            return await action(client).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AunException ex)
        {
            throw MapException(ex, what);
        }
    }

    internal static Exception MapException(AunException ex, string what) => ex switch
    {
        AunException.Unauthorized u => new AuthRequiredException(what + ": " + u.@detail),
        AunException.Api a when a.@status == 401 => new AuthRequiredException(what + ": " + a.@body.Message),
        AunException.Api a => new DuplicateApiException(
            what + " failed: HTTP " + a.@status + " " + a.@body.Message,
            a.@status,
            a.@body.Code,
            a.@body.Message,
            a.@body.JobId,
            a.@body.RetryAfter is { } secs ? TimeSpan.FromSeconds(secs) : null,
            isNetwork: false,
            inner: ex),
        AunException.RateLimited r => new DuplicateApiException(
            what + ": rate limited",
            429,
            "rate_limited",
            null,
            null,
            TimeSpan.FromMilliseconds(r.@retryAfterMs ?? 5000),
            isNetwork: false,
            inner: ex),
        AunException.Conflict c => MapCoded(what, 409, c.@code, c.@detail, ex),
        AunException.Forbidden f => MapCoded(what, 403, f.@code, f.@detail, ex),
        AunException.NotFound n => MapCoded(what, 404, n.@code, n.@detail, ex),
        AunException.InvalidInput i => MapCoded(what, 400, i.@code, i.@detail, ex),
        AunException.Http h => MapCoded(what, h.@status, h.@code, h.@detail, ex),
        AunException.Network or AunException.Offline => new DuplicateApiException(
            what + ": network unavailable",
            null,
            "network_error",
            null,
            null,
            null,
            isNetwork: true,
            inner: ex),
        _ => new DuplicateApiException(what + " failed: " + ex.GetType().Name, null, null, null, null, null, isNetwork: false, inner: ex),
    };

    private static DuplicateApiException MapCoded(string what, int status, string? code, string detail, Exception inner)
    {
        var studio = StudioApiException.FromServer(what + " failed: " + detail, status, code ?? StudioApiException.CodeFromBody(detail), inner: inner);
        return DuplicateApiException.FromStudioError(studio);
    }

    private static uint ClampLimit(int limit) => (uint)Math.Max(1, Math.Min(100, limit));

    private static int ClampInt(ulong value) => value > int.MaxValue ? int.MaxValue : (int)value;

    private static DateTimeOffset? ParseDate(string? value) =>
        !string.IsNullOrWhiteSpace(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    private static string FormatDate(DateTimeOffset value) =>
        value == DateTimeOffset.MinValue ? "" : value.ToString("O", CultureInfo.InvariantCulture);

    private static DuplicateGroupSummary FromCoreGroupSummary(CoreApi.GroupSummary s) => new()
    {
        Id = s.Id,
        Revision = s.Revision,
        Confidence = FromCoreConfidence(s.Confidence),
        Signals = FromCoreSignals(s.Signals),
        SuggestedKeeperId = s.SuggestedKeeperId,
        PinnedKeeperId = s.PinnedKeeperId,
        Keeper = FromCorePreview(s.Keeper),
        Channels = s.Channels.Select(FromCoreChannel).ToList(),
        MemberCount = ClampInt(s.MemberCount),
        CrossChannel = s.CrossChannel,
        CanRemove = s.CanRemove,
    };

    private static DuplicateGroup FromCoreGroup(CoreApi.Group g) => new()
    {
        Id = g.Id,
        Revision = g.Revision,
        Confidence = FromCoreConfidence(g.Confidence),
        Signals = FromCoreSignals(g.Signals),
        SuggestedKeeperId = g.SuggestedKeeperId,
        PinnedKeeperId = g.PinnedKeeperId,
        Keeper = FromCorePreview(g.Keeper),
        Channels = g.Channels.Select(FromCoreChannel).ToList(),
        MemberCount = ClampInt(g.MemberCount),
        CrossChannel = g.CrossChannel,
        CanRemove = g.CanRemove,
        Members = g.Members.Select(FromCoreVideo).ToList(),
        Matches = g.Matches.Select(m => new DuplicateMatch
        {
            LeftId = m.LeftId,
            RightId = m.RightId,
            Confidence = FromCoreConfidence(m.Confidence),
            Signals = FromCoreSignals(m.Signals),
        }).ToList(),
    };

    private static DuplicateVideoPreview FromCorePreview(CoreApi.VideoPreview v) => new()
    {
        Id = v.Id,
        Title = v.Title,
        TitleEn = v.TitleEn,
        TitleAr = v.TitleAr,
        ThumbnailUrl = v.ThumbnailUrl,
        DurationSeconds = v.DurationSeconds,
    };

    private static DuplicateChannelRef FromCoreChannel(CoreApi.GroupChannel c) => new()
    {
        Id = c.Id,
        Name = c.Name,
        NameEn = c.NameEn,
        NameAr = c.NameAr,
    };

    private static DuplicateVideoSummary FromCoreVideo(CoreApi.VideoSummary v) => new()
    {
        Id = v.Id,
        Title = v.Title,
        TitleEn = v.TitleEn,
        TitleAr = v.TitleAr,
        ThumbnailUrl = v.ThumbnailUrl,
        DurationSeconds = v.DurationSeconds,
        ChannelId = v.ChannelId,
        ChannelName = v.ChannelName,
        ChannelNameEn = v.ChannelNameEn,
        ChannelNameAr = v.ChannelNameAr,
        Format = v.Format == CoreApi.VideoFormat.Short ? "short" : "video",
        SizeBytes = v.SizeBytes is { } bytes ? (bytes > long.MaxValue ? long.MaxValue : (long)bytes) : null,
        Views = v.Views > long.MaxValue ? long.MaxValue : (long)v.Views,
        UploadedAt = ParseDate(v.UploadedAt) ?? DateTimeOffset.MinValue,
        PublishedAt = ParseDate(v.PublishedAt),
        Visibility = FromCoreVisibility(v.Visibility),
        IsDraft = v.IsDraft,
        ScheduledPublishAt = ParseDate(v.ScheduledPublishAt),
        HasChapters = v.HasChapters,
        CanRemove = v.CanRemove,
        CaptionLanguages = v.CaptionLanguages.ToList(),
        Playlists = v.Playlists.Select(p => new DuplicatePlaylistRef
        {
            Id = p.Id,
            Title = p.Title,
            TitleEn = p.TitleEn,
            TitleAr = p.TitleAr,
        }).ToList(),
    };

    private static DuplicateTrashItem FromCoreTrashItem(CoreApi.TrashItem t) => new()
    {
        Video = FromCoreVideo(t.Video),
        KeeperId = t.KeeperId,
        KeeperTitle = t.KeeperTitle,
        KeeperTitleEn = t.KeeperTitleEn,
        KeeperTitleAr = t.KeeperTitleAr,
        KeeperDeleted = t.KeeperDeleted,
        RemovedAt = ParseDate(t.RemovedAt) ?? DateTimeOffset.MinValue,
        RestorableUntil = ParseDate(t.RestorableUntil) ?? DateTimeOffset.MinValue,
        CanRestore = t.CanRestore,
    };

    private static DuplicatePlaylistGroup FromCorePlaylistGroup(CoreApi.PlaylistGroup g) => new()
    {
        VideoId = g.VideoId,
        Available = g.Available,
        Video = g.Video is { } v ? FromCorePreview(v) : null,
        SuggestedKeeperEntryId = g.SuggestedKeeperEntryId,
        Entries = g.Entries.Select(e => new DuplicatePlaylistEntry
        {
            Id = e.Id,
            Position = ClampInt(e.Position),
            AddedAt = ParseDate(e.AddedAt),
        }).ToList(),
    };

    private static DuplicateJob FromCoreJob(CoreApi.DuplicateJob j) => new()
    {
        Id = j.Id,
        Kind = FromCoreJobKind(j.Kind),
        Status = FromCoreJobStatus(j.Status),
        ChannelId = j.ChannelId,
        TargetId = j.TargetId,
        CreatedAt = ParseDate(j.CreatedAt) ?? DateTimeOffset.MinValue,
        StartedAt = ParseDate(j.StartedAt),
        FinishedAt = ParseDate(j.FinishedAt),
        Processed = ClampInt(j.Processed),
        Total = j.Total is { } t ? ClampInt(t) : null,
        Attempt = ClampInt(j.Attempt),
        Error = j.Error is { } e ? new DuplicateJobError { Code = e.Code, Message = e.Message } : null,
    };

    private static CoreApi.DuplicateJob ToCoreJob(DuplicateJob j) => new(
        Id: j.Id,
        Kind: ToCoreJobKind(j.Kind),
        Status: ToCoreJobStatus(j.Status),
        ChannelId: j.ChannelId,
        TargetId: j.TargetId,
        CreatedAt: FormatDate(j.CreatedAt),
        StartedAt: j.StartedAt is { } s ? FormatDate(s) : null,
        FinishedAt: j.FinishedAt is { } f ? FormatDate(f) : null,
        Processed: (ulong)Math.Max(0, j.Processed),
        Total: j.Total is { } total ? (ulong)Math.Max(0, total) : null,
        Attempt: (ulong)Math.Max(0, j.Attempt),
        Error: j.Error is { } e ? new CoreApi.JobError(e.Code, e.Message) : null);

    private static CoreApi.Confidence ToCoreConfidence(DuplicateConfidence c) => c switch
    {
        DuplicateConfidence.Exact => CoreApi.Confidence.Exact,
        DuplicateConfidence.Likely => CoreApi.Confidence.Likely,
        _ => CoreApi.Confidence.Possible,
    };

    private static DuplicateConfidence FromCoreConfidence(CoreApi.Confidence c) => c switch
    {
        CoreApi.Confidence.Exact => DuplicateConfidence.Exact,
        CoreApi.Confidence.Likely => DuplicateConfidence.Likely,
        _ => DuplicateConfidence.Possible,
    };

    private static IReadOnlyList<DuplicateSignal> FromCoreSignals(CoreApi.Signal[] signals)
    {
        var list = new List<DuplicateSignal>(signals.Length);
        foreach (var s in signals)
        {
            switch (s)
            {
                case CoreApi.Signal.ContentHash: list.Add(DuplicateSignal.ContentHash); break;
                case CoreApi.Signal.ImportSource: list.Add(DuplicateSignal.ImportSource); break;
                case CoreApi.Signal.UploadFingerprint: list.Add(DuplicateSignal.UploadFingerprint); break;
                case CoreApi.Signal.TitleDuration: list.Add(DuplicateSignal.TitleDuration); break;
                case CoreApi.Signal.ThumbnailDuration: list.Add(DuplicateSignal.ThumbnailDuration); break;
                case CoreApi.Signal.KeyframeDuration: list.Add(DuplicateSignal.KeyframeDuration); break;
                case CoreApi.Signal.RenditionDuration: list.Add(DuplicateSignal.RenditionDuration); break;
            }
        }

        return list;
    }

    private static string FromCoreVisibility(CoreApi.DuplicateVisibility v) => v switch
    {
        CoreApi.DuplicateVisibility.Public => "public",
        CoreApi.DuplicateVisibility.Unlisted => "unlisted",
        _ => "private",
    };

    private static CoreApi.CollectionType ToCoreCollectionType(DuplicatePlaylistCollectionType t) => t switch
    {
        DuplicatePlaylistCollectionType.Channel => CoreApi.CollectionType.Channel,
        DuplicatePlaylistCollectionType.Personal => CoreApi.CollectionType.Personal,
        _ => CoreApi.CollectionType.WatchLater,
    };

    private static DuplicateJobKind FromCoreJobKind(CoreApi.JobKind k) => k switch
    {
        CoreApi.JobKind.Scan => DuplicateJobKind.Scan,
        CoreApi.JobKind.Remove => DuplicateJobKind.Remove,
        CoreApi.JobKind.BulkRemove => DuplicateJobKind.BulkRemove,
        CoreApi.JobKind.PlaylistRemove => DuplicateJobKind.PlaylistRemove,
        CoreApi.JobKind.Restore => DuplicateJobKind.Restore,
        _ => DuplicateJobKind.Scan,
    };

    private static CoreApi.JobKind ToCoreJobKind(DuplicateJobKind k) => k switch
    {
        DuplicateJobKind.Scan => CoreApi.JobKind.Scan,
        DuplicateJobKind.Remove => CoreApi.JobKind.Remove,
        DuplicateJobKind.BulkRemove => CoreApi.JobKind.BulkRemove,
        DuplicateJobKind.PlaylistRemove => CoreApi.JobKind.PlaylistRemove,
        DuplicateJobKind.Restore => CoreApi.JobKind.Restore,
        _ => CoreApi.JobKind.Unknown,
    };

    private static DuplicateJobStatus FromCoreJobStatus(CoreApi.JobStatus s) => s switch
    {
        CoreApi.JobStatus.Queued => DuplicateJobStatus.Queued,
        CoreApi.JobStatus.Running => DuplicateJobStatus.Running,
        CoreApi.JobStatus.Retrying => DuplicateJobStatus.Retrying,
        CoreApi.JobStatus.Succeeded => DuplicateJobStatus.Succeeded,
        CoreApi.JobStatus.Failed => DuplicateJobStatus.Failed,
        CoreApi.JobStatus.Cancelled => DuplicateJobStatus.Cancelled,
        _ => DuplicateJobStatus.Failed,
    };

    private static CoreApi.JobStatus ToCoreJobStatus(DuplicateJobStatus s) => s switch
    {
        DuplicateJobStatus.Queued => CoreApi.JobStatus.Queued,
        DuplicateJobStatus.Running => CoreApi.JobStatus.Running,
        DuplicateJobStatus.Retrying => CoreApi.JobStatus.Retrying,
        DuplicateJobStatus.Succeeded => CoreApi.JobStatus.Succeeded,
        DuplicateJobStatus.Failed => CoreApi.JobStatus.Failed,
        DuplicateJobStatus.Cancelled => CoreApi.JobStatus.Cancelled,
        _ => CoreApi.JobStatus.Unknown,
    };
}
