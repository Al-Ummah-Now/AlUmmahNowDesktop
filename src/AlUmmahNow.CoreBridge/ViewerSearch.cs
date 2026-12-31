using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge
{
    public sealed record ViewerSearchQuery(string Text, string? Type = null, string? Format = null,
        string? Sort = null, string? Category = null, string? Cursor = null, string? Language = null, string? Date = null, int Limit = 20, string? Duration = null, bool Verified = false, string? ChannelId = null);

    public sealed record ViewerSearchItem(string Type, string? Id, LocalizedText Title, string? Subtitle,
        bool IsShort = false, long? Views = null, string? ThumbnailUrl = null, double ResumeSeconds = 0, double? Duration = null,
        DateTimeOffset? PublishedAt = null, string? AvatarUrl = null, long? Count = null, LocalizedText? Attribution = null, LiveStream? Live = null,
        string? ChannelId = null, IReadOnlyList<Collaborator>? Collaborators = null);

    /// <param name="ExpiresAt">When the first of its pictures' addresses ends; null when they do not, or the server does not say.</param>
    public sealed record ViewerSearchPage(IReadOnlyList<ViewerSearchItem> Items, string? NextCursor, DateTimeOffset? ExpiresAt = null);

    public sealed record ExploreCategory(string Value, LocalizedText Title, long Count, string? ArtworkUrl = null);
    public sealed record ExploreRail(LocalizedText Title, IReadOnlyList<ViewerSearchItem> Items);
    public sealed record ViewerExplorePage(IReadOnlyList<ExploreCategory> Categories,
        IReadOnlyList<ExploreRail> Seasonal, IReadOnlyList<ViewerSearchItem> NewChannels);
    public sealed record ExploreTrending(string Label, IReadOnlyList<ViewerSearchItem> Videos);

    public interface IViewerExploreClient
    {
        Task<ViewerExplorePage> ExploreAsync(string? language, CancellationToken cancellationToken);
        Task<ExploreTrending> TrendingAsync(string? language, CancellationToken cancellationToken);
    }

    /// <param name="HasCollaborations">It also holds what other channels credit this one on, which no count has.</param>
    public sealed record ViewerChannelTab(string Id, LocalizedText Title, bool HasCollaborations = false);
    public sealed record ViewerChannel(ViewerSearchItem Channel, LocalizedText Description,
        IReadOnlyList<ViewerChannelTab> Tabs, string? DefaultTab = null, string? CoverUrl = null);

    public enum ViewerCollection { History, Liked, WatchLater }
    public sealed record ViewerPlaylistPage(LocalizedText Title, ViewerSearchPage Page);
    /// <param name="Kind">What the section is, for the words above it when the channel gave it no title of its own.</param>
    public sealed record ViewerChannelSection(LocalizedText Title, IReadOnlyList<ViewerSearchItem> Items, string? Kind = null);

    public sealed record ViewerChannelAbout(LocalizedText Description, string? Location, string? Joined,
        long? Views, IReadOnlyList<(string Title, Uri Url)> Links);

    public interface IViewerCollectionsClient
    {
        Task<ViewerSearchPage> CollectionAsync(ViewerCollection collection, string? cursor, CancellationToken cancellationToken);
        Task<ViewerPlaylistPage> PlaylistAsync(string id, string? offset, CancellationToken cancellationToken);
        /// <summary>Twelve Shorts, newest first: from the newest, or after one of them.</summary>
        Task<ViewerSearchPage> ShortsAsync(string? after, CancellationToken cancellationToken);
        Task RecordProgressAsync(string account, string id, double seconds, double duration, CancellationToken cancellationToken);
        Task<ViewerChannelAbout> ChannelAboutAsync(string id, CancellationToken cancellationToken);
        Task<IReadOnlyList<ViewerChannelSection>> ChannelHomeAsync(string id, CancellationToken cancellationToken);
    }

    public interface IViewerBrowseClient
    {
        Task<ViewerChannel> ChannelAsync(string id, CancellationToken cancellationToken);
        Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken);
        Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken cancellationToken);
    }

    /// <summary>Whether the acting identity is subscribed to a channel, and how many are (null when the server does not say).</summary>
    public sealed record ChannelSubscription(bool IsSubscribed, long? Subscribers);

    /// <summary>
    /// A comment. <see cref="Role"/> is <c>creator</c> or <c>collaborator</c> on one written as the video's channel or as a
    /// channel credited on it; the server leaves it out for everyone else, and while collaborations are off.
    /// </summary>
    public sealed record ViewerComment(string Text, LocalizedText? Author = null, string? Role = null);

    /// <summary>Watch later, the signed-in person's own list whoever they act as.</summary>
    public interface IViewerSaves
    {
        Task<bool> IsSavedAsync(string videoId, CancellationToken token);

        /// <summary>Saves or removes; asking for what already is changes nothing.</summary>
        Task SetSavedAsync(string videoId, bool saved, CancellationToken token);
    }

    public interface IViewerCardActions
    {
        /// <summary>GET /api/channels/:id/subscriptions/status; signed out too, for the count.</summary>
        Task<ChannelSubscription> SubscriptionAsync(string channelId, CancellationToken token);

        /// <summary>Subscribes or unsubscribes; asking for what already is changes nothing.</summary>
        Task<ChannelSubscription> SetSubscribedAsync(string channelId, bool subscribed, CancellationToken token);
        Task<bool> ToggleSubscriptionAsync(string channelId, CancellationToken token);
        Task SetLikedAsync(string videoId, bool liked, CancellationToken token);
        Task<IReadOnlyList<ViewerComment>> CommentsAsync(string videoId, CancellationToken token);

        /// <summary>Posts a top-level comment as the acting identity (POST /api/videos/:id/comments).</summary>
        Task PostCommentAsync(string videoId, string text, CancellationToken token);
    }

    /// <summary>
    /// Who the viewer acts as: null for the person themselves, else a channel they own or help run. Card
    /// actions (subscribe, like, comment) send it as the website does, in the channelId header.
    /// </summary>
    public interface IViewerActingIdentity
    {
        string? ChannelId { get; }
    }

    /// <summary>The signed-in person as the Act as menu shows them: name (never an @handle) and photo.</summary>
    public sealed record ViewerPerson(string? Name, string? AvatarUrl);

    /// <summary>What the viewer's Act as menu lists: the person and the channels they can act as.</summary>
    public interface IViewerIdentityClient
    {
        /// <summary>GET /api/profile: the person's resolved name and photo.</summary>
        Task<ViewerPerson> MeAsync(string? language, CancellationToken cancellationToken);

        /// <summary>GET /api/channels/access: channels the person owns or holds a channel role on, with the role.</summary>
        Task<IReadOnlyList<Studio.StudioChannel>> MyChannelsAsync(CancellationToken cancellationToken);
    }

    public interface IViewerSearchClient
    {
        Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken);
        Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken);
    }
}
