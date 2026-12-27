using System;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Services
{
    public sealed class AppEnvironment
    {
        /// <summary>Of the brand this app is built for.</summary>
        public static readonly AppEnvironment Qa = Of(AppBrand.Current, production: false);
        public static readonly AppEnvironment Production = Of(AppBrand.Current, production: true);

        private AppEnvironment(string name, BrandHosts hosts)
        {
            Name = name;
            Hosts = hosts;
        }

        /// <summary>An environment of a brand: Admin opens any of them.</summary>
        public static AppEnvironment Of(BrandInfo brand, bool production) =>
            production ? new AppEnvironment("prod", brand.Production) : new AppEnvironment("qa", brand.Qa);

        /// <summary>
        /// Production for every tagged release, preview or full (AunProd=true); QA for local, dev and CI builds.
        /// AUN_ENV=qa or AUN_ENV=prod overrides it at run time.
        /// </summary>
#if AUN_PROD
        public static AppEnvironment BuildDefault => Production;
#else
        public static AppEnvironment BuildDefault => Qa;
#endif

        public string Name { get; }
        public BrandHosts Hosts { get; }

        /// <summary>The short-link host whose links open this environment's site.</summary>
        public string ShortLinkHost => Hosts.ShortLinks;
        public Uri VideosApi => Hosts.VideosApi;

        /// <summary>The videos site: its pages, such as Upgrade.</summary>
        public Uri Site => Hosts.Web;

        /// <summary>Where Studio opens help, watch and channel pages.</summary>
        public string StudioPages => Hosts.StudioPages;
        public Uri AuthIssuer => Hosts.Auth;

        /// <summary>Public PKCE clients registered in the auth server (no secret).</summary>
        public string ViewerClientId => Hosts.ViewerClient;
        public string StudioClientId => Hosts.StudioClient;

        /// <summary>"Admin (Windows)" (Auth migration 0038).</summary>
        public string AdminClientId => Hosts.AdminClient;

        /// <summary>admin-api, where the review queue lives.</summary>
        public Uri AdminApi => Hosts.AdminApi;

        /// <summary>The admin site: the pages the Admin app does not have.</summary>
        public Uri AdminSite => Hosts.Admin;

        /// <summary>Picks the environment from AUN_ENV; unset means the build default.</summary>
        public static AppEnvironment Resolve(string? value, AppEnvironment buildDefault) =>
            string.Equals(value, "prod", StringComparison.OrdinalIgnoreCase) ? Production
            : string.Equals(value, "qa", StringComparison.OrdinalIgnoreCase) ? Qa
            : buildDefault;
    }
}
