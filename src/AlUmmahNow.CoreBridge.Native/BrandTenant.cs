using AlUmmahNow.Core;

namespace AlUmmahNow.CoreBridge.Native;

/// <summary>
/// A brand in one environment, as aun-core's <see cref="Tenant"/>: every core client, sign-in, upload queue and report is made for
/// it, and the core refuses another brand's host, token or files (<c>wrong_tenant</c>). Pass the same paths for every brand: the
/// core leaves Al Ummah Now's where they are and keeps another's in <c>aun-tenants/&lt;id&gt;/</c> beside them.
/// </summary>
public sealed class BrandTenant
{
    private readonly string _id;
    private readonly Uri? _adminApi, _web;
    private readonly string? _shortLinks;
    private readonly Lazy<Tenant> _core;

    public BrandTenant(BrandInfo brand, BrandHosts hosts) : this(brand.Id, hosts.Auth, hosts.VideosApi, hosts.AdminApi, hosts.Web, hosts.ShortLinks)
    {
    }

    internal BrandTenant(string id, Uri auth, Uri videosApi, Uri? adminApi = null, Uri? web = null, string? shortLinks = null)
    {
        (_id, AuthIssuer, VideosApi, _adminApi, _web, _shortLinks) = (id, auth, videosApi, adminApi, web, shortLinks);
        // Made at first use: an app whose core cannot load still starts
        _core = new(() => new Tenant(new TenantConfig(_id, Origin(AuthIssuer), Origin(VideosApi), _adminApi is { } a ? Origin(a) : null, _web is { } w ? Origin(w) : null, _shortLinks)));
    }

    public Uri AuthIssuer { get; }
    public Uri VideosApi { get; }
    public Tenant Core => _core.Value;

    /// <summary>The same brand with its videos API elsewhere: the update test's own server.</summary>
    internal BrandTenant At(Uri videosApi) => new(_id, AuthIssuer, videosApi, _adminApi, _web, _shortLinks);

    private static string Origin(Uri uri) => uri.GetLeftPart(UriPartial.Authority);
}
