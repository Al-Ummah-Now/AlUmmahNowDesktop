using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Studio;
using CoreKind = AlUmmahNow.Core.SuggestionKind;
using Kind = AlUmmahNow.CoreBridge.Studio.SuggestionKind;

namespace AlUmmahNow.CoreBridge.Native.Studio;

/// <summary>
/// <see cref="IApiTransport"/> on aun-core's ApiClient, bound to the active account: a fresh token
/// on every call, one refresh on 401, retries for idempotent calls.
/// </summary>
public sealed class CoreApiTransport : IApiTransport
{
    private readonly CoreStudioAccounts _accounts;
    private readonly string _baseUrl;
    private readonly string _userAgent;
    private readonly Func<string?> _locale;
    private readonly object _gate = new();
    private (string UserId, string? Locale, ApiClient Client)? _client;

    public CoreApiTransport(CoreStudioAccounts accounts, Uri videosApi, string userAgent, string? locale)
        : this(accounts, videosApi, userAgent, () => locale)
    {
    }

    public CoreApiTransport(CoreStudioAccounts accounts, Uri videosApi, string userAgent, Func<string?> locale)
    {
        _accounts = accounts;
        _baseUrl = videosApi.AbsoluteUri.TrimEnd('/');
        _userAgent = userAgent;
        _locale = locale;
    }

    public async Task<string> SendAsync(ApiRequest request, CancellationToken cancellationToken = default)
    {
        var client = Client();
        try
        {
            if (request.PathTemplate != null)
            {
                var path = new PathCall(request.Method!, request.PathTemplate, request.PathParams, request.Query, request.Headers, request.BodyJson, request.IdempotencyKey, true);
                return (await client.RequestPath(path).WaitAsync(cancellationToken).ConfigureAwait(false)).Body;
            }

            var call = new ApiCall(request.OperationId, request.PathParams, request.Query, request.Headers, request.BodyJson, request.IdempotencyKey);
            var response = await client.Request(call).WaitAsync(cancellationToken).ConfigureAwait(false);
            return response.Body;
        }
        catch (AunException ex)
        {
            throw Map(ex, request.OperationId);
        }
    }

    public async Task<IReadOnlyList<Suggestion>> SuggestAsync(string text, string? channelId, int limit, CancellationToken cancellationToken = default)
    {
        var client = Client();
        try
        {
            // The core drops the HTTP request when its task is dropped; WaitAsync stops us waiting.
            var found = await client
                .SearchSuggestions(new SuggestionQuery(text, (uint)limit, new[] { CoreKind.Video, CoreKind.Query }, channelId))
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            return found.Select(s => new Suggestion(s.Text, ToKind(s.Kind), s.Id, s.Subtitle)).ToList();
        }
        catch (AunException ex)
        {
            throw Map(ex, "search suggestions");
        }
    }

    internal ApiClient Client()
    {
        var active = _accounts.Active ?? throw new AuthRequiredException("Not signed in");
        var locale = _locale();
        lock (_gate)
        {
            if (_client is { } c && c.UserId == active.UserId && string.Equals(c.Locale, locale, StringComparison.Ordinal))
                return c.Client;
            try
            {
                var config = new ApiClientConfig(_baseUrl, _userAgent, locale, 30_000, 3, AunClient.FromUserAgent(_userAgent));
                var created = _accounts.Manager.ApiClient(config, active.UserId);
                _client = (active.UserId, locale, created);
                return created;
            }
            catch (AunException.Unauthorized ex)
            {
                throw new AuthRequiredException("Not signed in: " + ex.@detail);
            }
        }
    }

    internal static Exception Map(AunException ex, string what) => ex switch
    {
        AunException.Unauthorized u => new AuthRequiredException(what + ": " + u.@detail),
        AunException.RateLimited r => new RateLimitedException(TimeSpan.FromMilliseconds(r.@retryAfterMs ?? 5000)),
        AunException.Api a when a.@status == 401 => new AuthRequiredException(what + ": " + a.@body.Message),
        AunException.Api a when a.@status == 429 => new RateLimitedException(TimeSpan.FromSeconds(a.@body.RetryAfter ?? 5)),
        AunException.Api a => StudioApiException.FromServer(what + " failed: HTTP " + a.@status + " " + a.@body.Message, a.@status, a.@body.Code, inner: ex),
        // 402 upgrade_required and 404 feature_off carry their code: the UI hides the entry point for them.
        AunException.Http h => StudioApiException.FromServer(what + " failed: HTTP " + h.@status + " " + h.@detail, h.@status, h.@code ?? StudioApiException.CodeFromBody(h.@detail), inner: ex),
        AunException.Forbidden f => StudioApiException.FromServer(what + " is not allowed: " + f.@detail, 403, f.@code ?? StudioApiException.CodeFromBody(f.@detail), inner: ex),
        // The core keeps a short body without a message as the detail: {"success":false,"code":"feature_off"}.
        AunException.NotFound n => StudioApiException.FromServer(what + " not found: " + n.@detail, 404, n.@code ?? StudioApiException.CodeFromBody(n.@detail), inner: ex),
        AunException.Conflict c => StudioApiException.FromServer(what + " conflict: " + c.@detail, 409, c.@code ?? StudioApiException.CodeFromBody(c.@detail), inner: ex),
        AunException.InvalidInput i => StudioApiException.FromServer(what + " rejected: " + i.@detail, 400, i.@code ?? StudioApiException.CodeFromBody(i.@detail), inner: ex),
        AunException.Network or AunException.Offline => new StudioApiException(what + ": network unavailable", null, ex),
        _ => new StudioApiException(what + " failed: " + ex.GetType().Name, null, ex),
    };

    private static Kind ToKind(CoreKind k) => k switch
    {
        CoreKind.Video => Kind.Video,
        CoreKind.Channel => Kind.Channel,
        CoreKind.Playlist => Kind.Playlist,
        CoreKind.Category => Kind.Category,
        _ => Kind.Query,
    };
}
