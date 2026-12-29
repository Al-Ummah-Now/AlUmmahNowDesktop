using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    public enum SubscriptionChangeKind
    {
        /// <summary>Asked to unsubscribe; the server has not answered yet.</summary>
        Leaving,
        Left,
        /// <summary>The unsubscribe did not go through.</summary>
        Stayed,
        Joined,
        /// <summary>The channel's page was opened; without a channel, all were marked as seen.</summary>
        Visited,
    }

    /// <summary>
    /// What the person did to their subscriptions, anywhere in the app: the Subscriptions page and All subscriptions follow
    /// it. A change is told before the server answers, and once more when it has.
    /// </summary>
    public sealed class SubscriptionChanges
    {
        public event Action<SubscriptionChangeKind, string?>? Told;

        public void Tell(SubscriptionChangeKind kind, string? channelId) => Told?.Invoke(kind, channelId);

        /// <summary>Unsubscribes with <paramref name="send"/>, and tells both the start and the end of it.</summary>
        public async Task<T> LeavingAsync<T>(string channelId, Func<Task<T>> send)
        {
            Tell(SubscriptionChangeKind.Leaving, channelId);
            var left = false;
            try
            {
                var result = await send();
                left = true;
                return result;
            }
            finally
            {
                Tell(left ? SubscriptionChangeKind.Left : SubscriptionChangeKind.Stayed, channelId);
            }
        }
    }

    /// <summary>Every Subscribe button of the viewer goes through this, so the lists of channels hear of it.</summary>
    internal sealed class ToldCardActions : IViewerCardActions
    {
        private readonly IViewerCardActions _actions;
        private readonly SubscriptionChanges _changes;

        public ToldCardActions(IViewerCardActions actions, SubscriptionChanges changes)
        {
            _actions = actions;
            _changes = changes;
        }

        public async Task<ChannelSubscription> SetSubscribedAsync(string channelId, bool subscribed, CancellationToken token)
        {
            if (!subscribed) return await _changes.LeavingAsync(channelId, () => _actions.SetSubscribedAsync(channelId, false, token));
            var now = await _actions.SetSubscribedAsync(channelId, true, token);
            _changes.Tell(SubscriptionChangeKind.Joined, channelId);
            return now;
        }

        public async Task<bool> ToggleSubscriptionAsync(string channelId, CancellationToken token)
        {
            var subscribed = await _actions.ToggleSubscriptionAsync(channelId, token);
            _changes.Tell(subscribed ? SubscriptionChangeKind.Joined : SubscriptionChangeKind.Left, channelId);
            return subscribed;
        }

        public Task<ChannelSubscription> SubscriptionAsync(string channelId, CancellationToken token) => _actions.SubscriptionAsync(channelId, token);
        public Task SetLikedAsync(string videoId, bool liked, CancellationToken token) => _actions.SetLikedAsync(videoId, liked, token);
        public Task<IReadOnlyList<ViewerComment>> CommentsAsync(string videoId, CancellationToken token) => _actions.CommentsAsync(videoId, token);
        public Task PostCommentAsync(string videoId, string text, CancellationToken token) => _actions.PostCommentAsync(videoId, text, token);
    }
}
