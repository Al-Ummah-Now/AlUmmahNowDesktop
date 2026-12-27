using System.Text.Json;
using AlUmmahNow.Core;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CoreApi = AlUmmahNow.Core;

namespace AlUmmahNow.CoreBridge.Native.Duplicates;

/// <summary>Adapts the viewer's <see cref="IAuthSession"/> to Core's <see cref="TokenSource"/>.</summary>
internal sealed class AuthSessionTokenSource : TokenSource
{
    private readonly IAuthSession _auth;

    public AuthSessionTokenSource(IAuthSession auth) => _auth = auth ?? throw new ArgumentNullException(nameof(auth));

    public string? AccessToken() => FetchToken();

    public string? Refresh() => FetchToken();

    private string? FetchToken()
    {
        if (_auth.Account == null) return null;
        try
        {
            return _auth.GetAccessTokenAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (AuthRequiredException)
        {
            return null;
        }
    }
}

/// <summary>
/// Production viewer library and duplicates host on <see cref="ApiClient"/> (AlUmmahNow.Core #95).
/// Recreates the native client when the active UI locale changes so <c>X-App-Locale</c> stays accurate.
/// </summary>
public sealed class CoreViewerDuplicatesHost
{
    private readonly BrandTenant _tenant;
    private readonly string _userAgent;
    private readonly Func<string?> _locale;
    private readonly AuthSessionTokenSource _tokens;
    private readonly object _gate = new();
    private (string? Locale, ApiClient Client)? _client;

    public CoreViewerDuplicatesHost(BrandTenant tenant, string userAgent, IAuthSession auth, Func<string?> locale)
    {
        _tenant = tenant ?? throw new ArgumentNullException(nameof(tenant));
        _userAgent = userAgent ?? throw new ArgumentNullException(nameof(userAgent));
        _tokens = new AuthSessionTokenSource(auth ?? throw new ArgumentNullException(nameof(auth)));
        _locale = locale ?? (() => "en");
        LibraryApi = new CoreViewerLibraryApi(GetClient, auth);
        DuplicatesApi = new CoreDuplicatesApi(GetClient);
    }

    public IViewerLibraryApi LibraryApi { get; }
    public IDuplicatesApi DuplicatesApi { get; }

    private ApiClient GetClient()
    {
        var locale = _locale();
        lock (_gate)
        {
            if (_client is { } cached && string.Equals(cached.Locale, locale, StringComparison.Ordinal))
                return cached.Client;
            var config = new ApiClientConfig(_tenant.Core.ApiUrl(), _userAgent, locale, 30_000, 3, AunClient.FromUserAgent(_userAgent));
            var created = ApiClient.ForTenant(_tenant.Core, config, _tokens);
            _client = (locale, created);
            return created;
        }
    }
}

/// <summary>
/// <see cref="IViewerLibraryApi"/> backed by AlUmmahNow.Core #95 (<see cref="ApiClient.DuplicateFeatures"/>,
/// <see cref="ApiClient.PlaylistsList"/> with <c>Mine: true</c>, and <c>get_WatchLaterList</c>).
/// Saved posts are intentionally excluded per the AUN-DUPLICATES contract.
/// </summary>
public sealed class CoreViewerLibraryApi : IViewerLibraryApi
{
    private static readonly Logger Logger = Log.For("library");

    private readonly Func<ApiClient> _getClient;
    private readonly IAuthSession _auth;

    public CoreViewerLibraryApi(Func<ApiClient> getClient, IAuthSession auth)
    {
        _getClient = getClient ?? throw new ArgumentNullException(nameof(getClient));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
    }

    public async Task<UserFeatures> GetFeaturesAsync(CancellationToken cancellationToken = default)
    {
        if (_auth.Account == null) return UserFeatures.None;
        try
        {
            var features = await _getClient().DuplicateFeatures(null).WaitAsync(cancellationToken).ConfigureAwait(false);
            var on = new List<string>(2);
            if (features.Duplicates) on.Add(UserFeatures.Duplicates);
            if (features.StudioDuplicates) on.Add(UserFeatures.StudioDuplicates);
            return new UserFeatures(on);
        }
        catch (AunException)
        {
            return UserFeatures.None;
        }
        catch (DllNotFoundException)
        {
            return UserFeatures.None;
        }
    }

    public async Task<IReadOnlyList<ViewerLibraryCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default)
    {
        if (_auth.Account == null) return Array.Empty<ViewerLibraryCollection>();

        var client = _getClient();
        var items = new List<ViewerLibraryCollection>();

        var watchLaterCount = await FetchWatchLaterCountAsync(client, cancellationToken).ConfigureAwait(false);
        items.Add(new ViewerLibraryCollection
        {
            Id = "me",
            CollectionType = DuplicatePlaylistCollectionType.WatchLater,
            Title = "Watch later",
            TitleEn = "Watch later",
            TitleAr = "المشاهدة لاحقًا",
            VideoCount = watchLaterCount,
        });

        try
        {
            var page = await client
                .PlaylistsList(new CoreApi.PlaylistQuery(Limit: 50, Cursor: null, ChannelId: null, Mine: true))
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var p in page.Data)
            {
                if (!string.IsNullOrEmpty(p.ChannelId)) continue;
                string? titleEn = null;
                string? titleAr = null;
                if (p.TitleLocalized != null)
                {
                    p.TitleLocalized.TryGetValue("en", out titleEn);
                    p.TitleLocalized.TryGetValue("ar", out titleAr);
                }

                items.Add(new ViewerLibraryCollection
                {
                    Id = p.Id,
                    CollectionType = DuplicatePlaylistCollectionType.Personal,
                    Title = p.Title,
                    TitleEn = titleEn,
                    TitleAr = titleAr,
                    VideoCount = p.Videos.Length,
                    ThumbnailUrl = p.ThumbnailUrl,
                });
            }
        }
        catch (AunException ex)
        {
            throw CoreDuplicatesApi.MapException(ex, "list personal playlists");
        }

        return items;
    }

    /// <summary>The one number needed is in every page, so the smallest page is asked for (the server allows 1 to 50).</summary>
    internal static ApiCall WatchLaterCall()
    {
        var empty = new Dictionary<string, string>();
        return new ApiCall("get_WatchLaterList", empty, new Dictionary<string, string> { ["limit"] = "1" }, empty, null, null);
    }

    /// <summary><c>{ success, result: { items, total, nextCursor } }</c> (api-videos watchLater.ts); null when there is no total.</summary>
    internal static int? WatchLaterCount(string? body)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        return doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
            && result.TryGetProperty("total", out var total) && total.ValueKind == JsonValueKind.Number && total.TryGetInt32(out var count)
            ? count : null;
    }

    private static async Task<int> FetchWatchLaterCountAsync(ApiClient client, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.Request(WatchLaterCall()).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (WatchLaterCount(response.Body) is { } count) return count;
            Logger.Warn("the Watch later list has no total");
        }
        catch (Exception ex) when (ex is AunException or JsonException)
        {
            Logger.Warn("the Watch later list could not be read: " + ex.GetType().Name);
        }

        return 0;
    }
}
