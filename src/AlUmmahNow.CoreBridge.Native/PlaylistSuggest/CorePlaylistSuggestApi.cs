using System.Globalization;
using ApiClient = AlUmmahNow.Core.ApiClient;
using AunCoreMethods = AlUmmahNow.Core.AunCoreMethods;
using AunException = AlUmmahNow.Core.AunException;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using CoreApi = AlUmmahNow.Core;

namespace AlUmmahNow.CoreBridge.Native.PlaylistSuggest;

/// <summary>
/// <see cref="IPlaylistSuggestApi"/> on AlUmmahNow.Core's typed playlist-suggestion bindings (Core #97): every
/// /api/v1/playlist-suggestions route, Core's jittered job poller and its action keys. Core sends the app's language,
/// so errors come back localized.
/// </summary>
public sealed class CorePlaylistSuggestApi : IPlaylistSuggestApi
{
    private readonly Func<ApiClient> _getClient;

    public CorePlaylistSuggestApi(Func<ApiClient> getClient) =>
        _getClient = getClient ?? throw new ArgumentNullException(nameof(getClient));

    public CorePlaylistSuggestApi(CoreApiTransport transport)
        : this((transport ?? throw new ArgumentNullException(nameof(transport))).Client)
    {
    }

    public string NewActionKey()
    {
        try
        {
            return AunCoreMethods.NewPlaylistSuggestActionKey();
        }
        catch (Exception ex) when (ex is DllNotFoundException or AunException)
        {
            return Guid.NewGuid().ToString("D");
        }
    }

    public async Task<PlaylistSuggestionsPage> ListAsync(string channelId, PlaylistSuggestionStatus status, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var query = new CoreApi.PlaylistSuggestionsQuery(
            ChannelId: channelId,
            Status: status == PlaylistSuggestionStatus.Dismissed ? CoreApi.PlaylistSuggestionStatus.Dismissed : CoreApi.PlaylistSuggestionStatus.Open,
            Cursor: string.IsNullOrEmpty(cursor) ? null : cursor,
            Limit: (uint)Math.Max(1, Math.Min(50, limit)));
        var page = await CallAsync(c => c.PlaylistSuggestions(query), "list playlist suggestions", cancellationToken).ConfigureAwait(false);
        return new PlaylistSuggestionsPage
        {
            Items = page.Items.Select(FromSummary).ToList(),
            NextCursor = page.NextCursor,
            LastScannedAt = ParseDate(page.LastScannedAt),
            ActiveJob = page.ActiveJob is { } job ? FromJob(job) : null,
        };
    }

    public async Task<PlaylistSuggestion> GetAsync(string channelId, string id, CancellationToken cancellationToken = default)
    {
        var s = await CallAsync(c => c.PlaylistSuggestion(id, channelId), "get playlist suggestion", cancellationToken).ConfigureAwait(false);
        return new PlaylistSuggestion
        {
            Id = s.Id,
            Revision = s.Revision,
            Kind = FromKind(s.Kind),
            Title = s.Title,
            TitleEn = s.TitleEn,
            TitleAr = s.TitleAr,
            MemberCount = ClampInt(s.MemberCount),
            Numbers = s.Numbers is { } n ? new PlaylistSuggestionNumbers { First = ClampLong(n.First), Last = ClampLong(n.Last) } : null,
            Previews = s.Previews.Select(FromPreview).ToList(),
            Dismissed = s.Dismissed,
            Members = s.Members.Select(FromMember).ToList(),
            MoreCount = ClampInt(s.MoreCount),
        };
    }

    public Task DismissAsync(string channelId, string id, string revision, string actionKey, CancellationToken cancellationToken = default) =>
        CallAsync(c => c.PlaylistSuggestionDismiss(id, channelId, revision, actionKey), "dismiss playlist suggestion", cancellationToken);

    public Task RestoreAsync(string channelId, string id, string actionKey, CancellationToken cancellationToken = default) =>
        CallAsync(c => c.PlaylistSuggestionRestore(id, channelId, actionKey), "restore playlist suggestion", cancellationToken);

    public Task AcceptAsync(string channelId, string id, string playlistId, string actionKey, CancellationToken cancellationToken = default) =>
        CallAsync(c => c.PlaylistSuggestionAccept(id, channelId, playlistId, actionKey), "accept playlist suggestion", cancellationToken);

    public async Task<PlaylistSuggestJob> ScanAsync(string channelId, string actionKey, CancellationToken cancellationToken = default) =>
        FromJob(await CallAsync(c => c.PlaylistSuggestScan(channelId, actionKey), "find playlist suggestions", cancellationToken).ConfigureAwait(false));

    public async Task<PlaylistSuggestJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default) =>
        FromJob(await CallAsync(c => c.PlaylistSuggestJob(jobId, channelId), "get playlist suggestion job", cancellationToken).ConfigureAwait(false));

    public async Task<PlaylistSuggestJob> PollJobAsync(string channelId, PlaylistSuggestJob job, CancellationToken cancellationToken = default)
    {
        if (!job.IsActive) return job;
        return FromJob(await CallAsync(c => c.PlaylistSuggestPollJob(ToJob(job), channelId), "poll playlist suggestion job", cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<SuggestedVideo>> SuggestedVideosAsync(string channelId, string? playlistId, IReadOnlyList<string> seed, int limit, CancellationToken cancellationToken = default)
    {
        var query = new CoreApi.SuggestedVideosQuery(
            ChannelId: channelId,
            PlaylistId: string.IsNullOrEmpty(playlistId) ? null : playlistId,
            Seed: PlaylistSuggestText.Seed(seed).ToArray(),
            Limit: (uint)Math.Max(1, Math.Min(24, limit)));
        var found = await CallAsync(c => c.SuggestedVideos(query), "suggested videos", cancellationToken).ConfigureAwait(false);
        return found.Items.Select(i => new SuggestedVideo
        {
            Video = FromMember(i.Video),
            Reason = i.Reason switch
            {
                CoreApi.SuggestedVideoReason.NextInSeries => SuggestedVideoReason.NextInSeries,
                CoreApi.SuggestedVideoReason.MissingInSeries => SuggestedVideoReason.MissingInSeries,
                CoreApi.SuggestedVideoReason.Related => SuggestedVideoReason.Related,
                _ => SuggestedVideoReason.Unknown,
            },
            Number = i.Number is { } n ? ClampLong(n) : null,
        }).ToList();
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
            throw Map(ex, what);
        }
    }

    internal static Exception Map(AunException ex, string what) => ex switch
    {
        AunException.Unauthorized u => new AuthRequiredException(what + ": " + u.@detail),
        AunException.Api a when a.@status == 401 => new AuthRequiredException(what + ": " + a.@body.Message),
        AunException.Api a => new PlaylistSuggestApiException(what + " failed: HTTP " + a.@status + " " + a.@body.Message, a.@status, a.@body.Code, inner: ex),
        AunException.RateLimited => new PlaylistSuggestApiException(what + ": rate limited", 429, "rate_limited", inner: ex),
        AunException.Conflict c => Coded(what, 409, c.@code, c.@detail, ex),
        AunException.Forbidden f => Coded(what, 403, f.@code, f.@detail, ex),
        AunException.NotFound n => Coded(what, 404, n.@code, n.@detail, ex),
        AunException.InvalidInput i => Coded(what, 400, i.@code, i.@detail, ex),
        AunException.Http h => Coded(what, h.@status, h.@code, h.@detail, ex),
        AunException.Network or AunException.Offline => new PlaylistSuggestApiException(what + ": network unavailable", null, "network_error", isNetwork: true, inner: ex),
        _ => new PlaylistSuggestApiException(what + " failed: " + ex.GetType().Name, inner: ex),
    };

    private static PlaylistSuggestApiException Coded(string what, int status, string? code, string detail, Exception inner) =>
        new(what + " failed: " + detail, status, code ?? AlUmmahNow.CoreBridge.Studio.StudioApiException.CodeFromBody(detail), inner: inner);

    private static PlaylistSuggestionSummary FromSummary(CoreApi.PlaylistSuggestionSummary s) => new()
    {
        Id = s.Id,
        Revision = s.Revision,
        Kind = FromKind(s.Kind),
        Title = s.Title,
        TitleEn = s.TitleEn,
        TitleAr = s.TitleAr,
        MemberCount = ClampInt(s.MemberCount),
        Numbers = s.Numbers is { } n ? new PlaylistSuggestionNumbers { First = ClampLong(n.First), Last = ClampLong(n.Last) } : null,
        Previews = s.Previews.Select(FromPreview).ToList(),
        Dismissed = s.Dismissed,
    };

    private static PlaylistSuggestVideoPreview FromPreview(CoreApi.PlaylistSuggestVideoPreview p) => new()
    {
        Id = p.Id,
        Title = p.Title,
        TitleEn = p.TitleEn,
        TitleAr = p.TitleAr,
        ThumbnailUrl = p.ThumbnailUrl,
        DurationSeconds = p.DurationSeconds,
    };

    private static PlaylistSuggestionMember FromMember(CoreApi.PlaylistSuggestionMember m) => new()
    {
        Id = m.Id,
        Title = m.Title,
        TitleEn = m.TitleEn,
        TitleAr = m.TitleAr,
        ThumbnailUrl = m.ThumbnailUrl,
        DurationSeconds = m.DurationSeconds,
        Number = m.Number is { } n ? ClampLong(n) : null,
        IsShort = m.IsShort,
        Visibility = m.Visibility switch
        {
            CoreApi.PlaylistSuggestVisibility.Public => PlaylistSuggestVisibility.Public,
            CoreApi.PlaylistSuggestVisibility.Unlisted => PlaylistSuggestVisibility.Unlisted,
            CoreApi.PlaylistSuggestVisibility.Private => PlaylistSuggestVisibility.Private,
            _ => PlaylistSuggestVisibility.Unknown,
        },
        IsDraft = m.IsDraft,
        ScheduledPublishAt = ParseDate(m.ScheduledPublishAt),
        Playlists = m.Playlists.Select(p => new PlaylistSuggestMemberPlaylist { Id = p.Id, Title = p.Title }).ToList(),
    };

    private static PlaylistSuggestionKind FromKind(CoreApi.PlaylistSuggestionKind kind) => kind switch
    {
        CoreApi.PlaylistSuggestionKind.Series => PlaylistSuggestionKind.Series,
        CoreApi.PlaylistSuggestionKind.Topic => PlaylistSuggestionKind.Topic,
        _ => PlaylistSuggestionKind.Unknown,
    };

    internal static PlaylistSuggestJob FromJob(CoreApi.PlaylistSuggestJob j) => new()
    {
        Id = j.Id,
        Status = j.Status switch
        {
            CoreApi.PlaylistSuggestJobStatus.Queued => PlaylistSuggestJobStatus.Queued,
            CoreApi.PlaylistSuggestJobStatus.Running => PlaylistSuggestJobStatus.Running,
            CoreApi.PlaylistSuggestJobStatus.Retrying => PlaylistSuggestJobStatus.Retrying,
            CoreApi.PlaylistSuggestJobStatus.Succeeded => PlaylistSuggestJobStatus.Succeeded,
            CoreApi.PlaylistSuggestJobStatus.Failed => PlaylistSuggestJobStatus.Failed,
            CoreApi.PlaylistSuggestJobStatus.Cancelled => PlaylistSuggestJobStatus.Cancelled,
            _ => PlaylistSuggestJobStatus.Unknown,
        },
        CreatedAt = ParseDate(j.CreatedAt) ?? DateTimeOffset.MinValue,
        FinishedAt = ParseDate(j.FinishedAt),
        Processed = ClampInt(j.Processed),
        Error = j.Error is { } e ? new PlaylistSuggestJobError { Code = e.Code, Message = e.Message } : null,
    };

    internal static CoreApi.PlaylistSuggestJob ToJob(PlaylistSuggestJob j) => new(
        Id: j.Id,
        Status: j.Status switch
        {
            PlaylistSuggestJobStatus.Queued => CoreApi.PlaylistSuggestJobStatus.Queued,
            PlaylistSuggestJobStatus.Running => CoreApi.PlaylistSuggestJobStatus.Running,
            PlaylistSuggestJobStatus.Retrying => CoreApi.PlaylistSuggestJobStatus.Retrying,
            PlaylistSuggestJobStatus.Succeeded => CoreApi.PlaylistSuggestJobStatus.Succeeded,
            PlaylistSuggestJobStatus.Failed => CoreApi.PlaylistSuggestJobStatus.Failed,
            PlaylistSuggestJobStatus.Cancelled => CoreApi.PlaylistSuggestJobStatus.Cancelled,
            _ => CoreApi.PlaylistSuggestJobStatus.Unknown,
        },
        CreatedAt: j.CreatedAt == DateTimeOffset.MinValue ? "" : j.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
        FinishedAt: j.FinishedAt?.ToString("O", CultureInfo.InvariantCulture),
        Processed: (ulong)Math.Max(0, j.Processed),
        Error: j.Error is { } e ? new CoreApi.PlaylistSuggestJobError(e.Code, e.Message) : null);

    private static int ClampInt(ulong value) => value > int.MaxValue ? int.MaxValue : (int)value;

    private static long ClampLong(ulong value) => value > long.MaxValue ? long.MaxValue : (long)value;

    private static DateTimeOffset? ParseDate(string? value) =>
        !string.IsNullOrWhiteSpace(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;
}
