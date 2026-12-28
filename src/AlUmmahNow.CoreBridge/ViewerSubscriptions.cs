using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge
{
    /// <summary>A channel the viewer is subscribed to.</summary>
    /// <param name="Subscribers">Null when the server does not say, or when there is none.</param>
    /// <param name="LatestVideoAt">Null when the server does not say, or when the channel has no public video.</param>
    public sealed record SubscribedChannel(string Id, LocalizedText Name, string? Handle = null, string? AvatarUrl = null,
        bool IsLive = false, bool HasNew = false, long? Subscribers = null, DateTimeOffset? LatestVideoAt = null)
    {
        /// <summary>The name in the reader's language, else the channel's own, else its @handle.</summary>
        public string DisplayName(string language) => Name.For(language) is { Length: > 0 } name && !string.IsNullOrWhiteSpace(name) ? name
            : string.IsNullOrEmpty(Handle) ? "" : "@" + Handle!.TrimStart('@');
    }

    /// <param name="Total">Every subscription, also the channels that cannot be shown.</param>
    public sealed record SubscribedChannelsRowPage(IReadOnlyList<SubscribedChannel> Channels, int Total, bool HasMore);

    public enum SubscriptionSort { Activity, Name, Recent, Oldest }
    public enum SubscriptionFilter { All, New, Live }

    public sealed record SubscribedChannelsQuery(string Text = "", SubscriptionFilter Filter = SubscriptionFilter.All,
        SubscriptionSort Sort = SubscriptionSort.Activity, string Language = "en")
    {
        public bool IsNarrowed => Text.Length > 0 || Filter != SubscriptionFilter.All;
    }

    /// <summary>How many channels each filter has, whatever is searched for.</summary>
    public sealed record SubscriptionCounts(int All, int New, int Live);

    /// <param name="Total">The channels that match the question.</param>
    /// <param name="Counts">Null when the server only has the plain list: then nothing can be searched, filtered or ordered.</param>
    public sealed record SubscribedChannelsPage(IReadOnlyList<SubscribedChannel> Channels, int Total, bool HasMore, SubscriptionCounts? Counts);

    /// <summary>What an unsubscribe ended, so that Undo can put all of it back.</summary>
    /// <param name="Subscribers">Who was subscribed: <c>me</c>, or the id of a channel of the person's.</param>
    /// <param name="Bell">The notification choice that went with it; null when the server does not say.</param>
    public sealed record EndedSubscription(string ChannelId, IReadOnlyList<string> Subscribers, string? Bell);

    /// <summary>The person's own subscriptions: never as the acting channel.</summary>
    public interface IViewerSubscriptionsClient
    {
        /// <summary>GET /api/profile/subscriptions/menu: live first, then new, then by newest video. Pages from 1.</summary>
        Task<SubscribedChannelsRowPage> SubscribedRowAsync(int page, CancellationToken cancellationToken);

        /// <summary>GET /api/profile/subscriptions: every channel, searched, filtered and ordered by the server. Pages from 1.</summary>
        Task<SubscribedChannelsPage> SubscribedChannelsAsync(SubscribedChannelsQuery query, int page, CancellationToken cancellationToken);

        /// <summary>The channel's videos are not new any more; null for every channel.</summary>
        Task MarkVisitedAsync(string? channelId, CancellationToken cancellationToken);

        /// <summary>Ends every subscription the person has to the channel, as themselves and as their channels.</summary>
        Task<EndedSubscription> UnsubscribeAsync(string channelId, CancellationToken cancellationToken);

        /// <summary>Puts back what <see cref="UnsubscribeAsync"/> ended.</summary>
        Task ResubscribeAsync(EndedSubscription ended, CancellationToken cancellationToken);
    }
}
