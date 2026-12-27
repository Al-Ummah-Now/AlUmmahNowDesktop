using System;

namespace AlUmmahNow.CoreBridge
{
    /// <summary>
    /// One brand (tenant) of the platform: its ID, names and servers. <c>default</c> is Al Ummah Now. A viewer, Studio or TV
    /// app knows its own alone (<see cref="AppBrand"/>, written by scripts/brands.mjs); Admin has them all.
    /// </summary>
    public sealed class BrandInfo
    {
        public const string DefaultId = "default";

        public BrandInfo(string id, string nameEn, string nameAr, bool arabicFeminine, string channelSites, BrandHosts production, BrandHosts qa)
        {
            Id = id;
            NameEn = nameEn;
            NameAr = nameAr;
            ArabicFeminine = arabicFeminine;
            ChannelSites = channelSites;
            Production = production;
            Qa = qa;
        }

        /// <summary>The tenant ID.</summary>
        public string Id { get; }
        public string NameEn { get; }
        public string NameAr { get; }

        /// <summary>Verbs and adjectives agree with the Arabic name: «أوقفته الأمة الآن».</summary>
        public bool ArabicFeminine { get; }

        /// <summary>The domain channels' own sites are under.</summary>
        public string ChannelSites { get; }
        public BrandHosts Production { get; }
        public BrandHosts Qa { get; }

        public string Name(string language) => language == "ar" ? NameAr : NameEn;
    }

    /// <summary>A brand's servers in one environment, and the sign-in clients of its apps (public, no secret).</summary>
    public sealed class BrandHosts
    {
        public BrandHosts(string videosApi, string auth, string adminApi, string admin, string web, string shortLinks, string site, string studioPages, string viewerClient, string studioClient, string adminClient)
        {
            VideosApi = new Uri("https://" + videosApi);
            Auth = new Uri("https://" + auth);
            AdminApi = new Uri("https://" + adminApi);
            Admin = new Uri("https://" + admin + "/");
            Web = new Uri("https://" + web + "/");
            ShortLinks = shortLinks;
            Site = site;
            StudioPages = studioPages;
            ViewerClient = viewerClient;
            StudioClient = studioClient;
            AdminClient = adminClient;
        }

        public Uri VideosApi { get; }
        public Uri Auth { get; }
        public Uri AdminApi { get; }

        /// <summary>The staff's admin site.</summary>
        public Uri Admin { get; }

        /// <summary>The videos site.</summary>
        public Uri Web { get; }
        public string ShortLinks { get; }

        /// <summary>The site's address as people say it; web Studio is there.</summary>
        public string Site { get; }

        /// <summary>Where desktop Studio opens help, watch and channel pages: an origin with no "/" at its end.</summary>
        public string StudioPages { get; }
        public string ViewerClient { get; }
        public string StudioClient { get; }
        public string AdminClient { get; }
    }
}
