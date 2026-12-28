using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge.Studio;
using T = AlUmmahNow.CoreBridge.Studio.ChannelSectionTypes;

namespace AlUmmahNow.Studio.Customization;

/// <summary>A card in Add section: a type, with the order or filter it starts with (Past live streams is its own card).</summary>
public sealed record SectionCard(string Type, string? Sort = null, string? LiveFilter = null)
{
    /// <summary>The card's label and icon key (shorts_popular and live_streams_past read differently).</summary>
    public string Key => SectionRules.LabelKey(Type, Sort, LiveFilter);
}

/// <summary>A card as Add section offers it: open, or already on the channel; with the options it opens with.</summary>
public sealed record SectionChoice(SectionCard Card, bool Available, SectionCard Preset);

/// <summary>The channel-page section rules shared with the web (shared-types channel-section.ts, docs/specs/CHANNEL-SECTIONS.md).</summary>
public static class SectionRules
{
    public const int MaxSections = 12;
    public const int MaxTitle = 100;
    public const int MaxVideos = 20;
    public const int MaxPlaylists = 10;
    public const int MaxChannels = 20;
    public const int DefaultItemCount = 12;
    public const int DefaultPostCount = 3;

    public static readonly IReadOnlyList<int> CountChoices = new[] { 4, 6, 8, 12, 16, 20 };
    public static readonly IReadOnlyList<int> PostCountChoices = new[] { 1, 2, 3, 4, 5, 6 };

    /// <summary>Add section's groups, in the spec's order (§9).</summary>
    public static readonly IReadOnlyList<(string Id, IReadOnlyList<string> Types)> Groups = new (string, IReadOnlyList<string>)[]
    {
        ("videos", new[] { T.Spotlight, T.FeaturedVideos, T.RecentUploads, T.PopularUploads, T.Shorts, T.LiveStreams, T.Collaborations, T.LikedVideos }),
        ("playlists", new[] { T.SinglePlaylist, T.MultiplePlaylists, T.CreatedPlaylists }),
        ("channels", new[] { T.FeaturedChannels, T.SubscribedChannels }),
        ("community", new[] { T.CommunityPosts }),
    };

    public static readonly IReadOnlySet<string> TitleRequired = new HashSet<string> { T.MultiplePlaylists, T.FeaturedChannels };

    /// <summary>Only the owner may show these publicly: their subscriptions and likes.</summary>
    public static readonly IReadOnlySet<string> ConsentRequired = new HashSet<string> { T.SubscribedChannels, T.LikedVideos };

    /// <summary>Types with an item count to choose.</summary>
    public static readonly IReadOnlySet<string> CountTypes = new HashSet<string>
    {
        T.RecentUploads, T.PopularUploads, T.Shorts, T.LiveStreams, T.Collaborations, T.LikedVideos, T.SinglePlaylist, T.CreatedPlaylists, T.SubscribedChannels,
    };

    /// <summary>How many of a type a channel may have (Shorts per order, live per filter); the rest are open.</summary>
    public static readonly IReadOnlyDictionary<string, int> Limits = new Dictionary<string, int>
    {
        [T.Spotlight] = 1, [T.RecentUploads] = 1, [T.PopularUploads] = 1, [T.Shorts] = 1, [T.LiveStreams] = 1, [T.Collaborations] = 1,
        [T.LikedVideos] = 1, [T.CreatedPlaylists] = 1, [T.SubscribedChannels] = 1, [T.CommunityPosts] = 1,
    };

    private static readonly Regex GeneratedTitle = new(@"^[a-z_]+ section$", RegexOptions.CultureInvariant);

    public static string LimitKey(string type, string? sort, string? liveFilter) => type switch
    {
        T.Shorts => "shorts:" + (string.IsNullOrEmpty(sort) ? "latest" : sort),
        T.LiveStreams => "live_streams:" + (string.IsNullOrEmpty(liveFilter) ? "live_and_upcoming" : liveFilter),
        _ => type,
    };

    public static string LabelKey(string type, string? sort, string? liveFilter) =>
        type == T.Shorts && sort == "popular" ? "shorts_popular"
        : type == T.LiveStreams && liveFilter == "past" ? "live_streams_past"
        : type;

    public static string LabelKey(ChannelSection section) => LabelKey(section.Type, section.Sort, section.LiveFilter);

    /// <summary>The spotlight always leads the Home tab: it isn't moved.</summary>
    public static bool IsPinned(ChannelSection section) => section.Type == T.Spotlight;

    /// <summary>A group's cards; live streams have one per filter.</summary>
    public static IReadOnlyList<SectionCard> Cards(IReadOnlyList<string> types) => types
        .SelectMany(type => type == T.LiveStreams
            ? new[] { new SectionCard(type, LiveFilter: "live_and_upcoming"), new SectionCard(type, LiveFilter: "past") }
            : new[] { new SectionCard(type) })
        .ToList();

    /// <summary>
    /// Whether a card can still be added, and with which options. Shorts can be added once per order, so its card
    /// stays open (as Popular Shorts) until both orders exist.
    /// </summary>
    public static SectionChoice Availability(SectionCard card, IEnumerable<ChannelSection> existing)
    {
        var sections = existing.ToList();
        if (!Limits.TryGetValue(card.Type, out var limit)) return new SectionChoice(card, true, card);
        int Count(string key) => sections.Count(s => LimitKey(s.Type, s.Sort, s.LiveFilter) == key);
        if (card.Type == T.Shorts)
        {
            if (Count("shorts:latest") < limit) return new SectionChoice(card, true, card with { Sort = "latest" });
            if (Count("shorts:popular") < limit) return new SectionChoice(card, true, card with { Sort = "popular" });
            return new SectionChoice(card, false, card);
        }

        return new SectionChoice(card, Count(LimitKey(card.Type, card.Sort, card.LiveFilter)) < limit, card);
    }

    /// <summary>The owner's title, or the default (titles older clients wrote, "recent_uploads section", count as unset).</summary>
    public static string ResolveTitle(string? title, string fallback)
    {
        var trimmed = (title ?? "").Trim();
        return trimmed.Length == 0 || GeneratedTitle.IsMatch(trimmed) ? fallback : trimmed;
    }

    /// <summary>What the section shows, as a key and a count ("Videos: 3"), or Automatic content.</summary>
    public static (string Key, int Count) Summary(ChannelSection s)
    {
        var spotlight = (s.TrailerVideoId != null ? 1 : 0) + (s.ReturningVideoId != null ? 1 : 0);
        if (s.VideoIds.Count > 0) return ("studio.sections.videosCount", s.VideoIds.Count);
        if (spotlight > 0) return ("studio.sections.videosCount", spotlight);
        if (s.PlaylistIds.Count > 0) return ("studio.sections.playlistsCount", s.PlaylistIds.Count);
        if (!string.IsNullOrEmpty(s.PlaylistId)) return ("studio.sections.playlistsCount", 1);
        if (s.ChannelIds.Count > 0) return ("studio.sections.channelsCount", s.ChannelIds.Count);
        return ("studio.sections.automaticContent", 0);
    }

    /// <summary>The API's stable error codes (§8.2) that have their own words.</summary>
    public static readonly IReadOnlySet<string> ErrorCodes = new HashSet<string>
    {
        "section_limit", "section_type_limit", "owner_consent_required", "consent_required", "invalid_video",
        "invalid_playlist", "invalid_channel", "validation_failed", "forbidden",
    };

    /// <summary>A rejected write, in the viewer's language.</summary>
    public static string ErrorKey(StudioApiException e)
    {
        var code = e.Code ?? (e.Status == 403 ? "forbidden" : null);
        return code != null && ErrorCodes.Contains(code) ? "studio.sections.error." + code : "studio.sections.error.generic";
    }

    /// <summary>The video id in a pasted link or id: /video?vid=ID, ?v=ID, /video/ID, /shorts/ID, /watch/ID, or a bare id.</summary>
    public static string? ExtractVideoId(string? input)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) return null;
        var id = new Regex("^[A-Za-z0-9_-]{4,64}$", RegexOptions.CultureInvariant);
        if (id.IsMatch(text)) return text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;
        var query = Query(uri.Query);
        var fromQuery = query.TryGetValue("vid", out var vid) && vid.Length > 0 ? vid : query.TryGetValue("v", out var v) ? v : null;
        if (fromQuery != null && id.IsMatch(fromQuery)) return fromQuery;

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var marker = Array.FindIndex(parts, p => p is "video" or "shorts" or "watch");
        var candidate = marker >= 0 && marker + 1 < parts.Length ? Uri.UnescapeDataString(parts[marker + 1]) : null;
        return candidate != null && id.IsMatch(candidate) ? candidate : null;
    }

    /// <summary>
    /// A URL's query, the first value of each name, as URLSearchParams.get reads it: a repeated name is not an error,
    /// "+" is a space, and a name without "=" has an empty value.
    /// </summary>
    public static Dictionary<string, string> Query(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)))
        {
            try
            {
                map.TryAdd(Uri.UnescapeDataString(pair[0].Replace('+', ' ')), pair.Length == 2 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "");
            }
            catch (UriFormatException)
            {
                // A malformed escape: that pair is skipped
            }
        }

        return map;
    }
}
