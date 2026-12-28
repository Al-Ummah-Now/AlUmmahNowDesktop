using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// The channels at the top of the Subscriptions page, in the server's order and read page by page. It outlives the page,
    /// so coming back shows them at once while they are read again.
    /// </summary>
    public sealed class SubscribedChannelsRowViewModel
    {
        /// <summary>Pages without one channel to show that are read past in one go; only a server at fault has more.</summary>
        private const int EmptyPages = 20;
        private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(1);

        private readonly IViewerSubscriptionsClient _client;
        private readonly Func<DateTimeOffset> _now;
        /// <summary>Hidden while the server is asked, so that an answer already on its way cannot bring the channel back.</summary>
        private readonly HashSet<string> _leaving = new();
        private readonly CancellationToken _token;
        private List<SubscribedChannel> _known = new();
        private int _total;
        private int _page;
        private int _request;
        private DateTimeOffset? _read;

        public SubscribedChannelsRowViewModel(IViewerSubscriptionsClient client, SubscriptionChanges changes, CancellationToken token = default,
            Func<DateTimeOffset>? now = null)
        {
            _client = client;
            _token = token;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            changes.Told += Follow;
            token.Register(() => changes.Told -= Follow);
        }

        public event Action? Changed;

        public LoadState State { get; private set; } = LoadState.Loading;
        public bool HasMore { get; private set; }
        public bool IsLoadingMore { get; private set; }

        /// <summary>A later page could not be read; what is there stays.</summary>
        public bool MoreFailed { get; private set; }

        public IReadOnlyList<SubscribedChannel> Channels => Shown(_known);

        /// <summary>Every subscription, also those that cannot be shown.</summary>
        public int Count => Math.Max(0, _total - _leaving.Count);

        /// <summary>Read, and there is not one subscription.</summary>
        public bool HasNone => State == LoadState.Content && Count == 0;

        private List<SubscribedChannel> Shown(IEnumerable<SubscribedChannel> channels) => channels.Where(c => !_leaving.Contains(c.Id)).ToList();

        /// <summary>Reads from the start, as many pages as are shown. What is shown stays until the answer, and when there is none.</summary>
        public async Task LoadAsync()
        {
            var mine = ++_request;
            if (State == LoadState.Error) State = LoadState.Loading;
            IsLoadingMore = false;
            Changed?.Invoke();
            var shownPages = Math.Max(1, _page);
            var read = new List<SubscribedChannel>();
            var number = 0;
            var failedLater = false;
            SubscribedChannelsRowPage? answer = null;
            do
            {
                var next = await ReadAsync(number + 1);
                if (mine != _request || _token.IsCancellationRequested) return;
                if (next == null)
                {
                    if (answer == null)
                    {
                        if (State != LoadState.Content) State = LoadState.Error;
                        Changed?.Invoke();
                        return;
                    }

                    failedLater = true;
                }
                else
                {
                    answer = next;
                    number++;
                    Add(next.Channels, read);
                }
            }
            while (!failedLater && answer!.HasMore && (number < shownPages || (Shown(read).Count == 0 && number < EmptyPages)));

            _known = read;
            _total = answer!.Total;
            _page = number;
            HasMore = answer.HasMore;
            MoreFailed = failedLater;
            _read = _now();
            State = LoadState.Content;
            Changed?.Invoke();
        }

        /// <summary>Reads on until there is another channel to show.</summary>
        public async Task LoadMoreAsync()
        {
            if (State != LoadState.Content || !HasMore || IsLoadingMore) return;
            IsLoadingMore = true;
            MoreFailed = false;
            Changed?.Invoke();
            var mine = _request;
            var before = Channels.Count;
            for (var pages = 0; HasMore && Channels.Count == before && pages < EmptyPages; pages++)
            {
                var next = await ReadAsync(_page + 1);
                if (mine != _request || _token.IsCancellationRequested) return;
                if (next == null)
                {
                    MoreFailed = true;
                    break;
                }

                Add(next.Channels, _known);
                _total = next.Total;
                HasMore = next.HasMore;
                _page++;
            }

            IsLoadingMore = false;
            Changed?.Invoke();
        }

        /// <summary>Back at the window after more than a minute: who is live has likely changed.</summary>
        public Task RefreshIfStaleAsync() => _read is { } read && _now() - read > StaleAfter ? LoadAsync() : Task.CompletedTask;

        /// <summary>One page, or null when it cannot be read.</summary>
        private async Task<SubscribedChannelsRowPage?> ReadAsync(int page)
        {
            try
            {
                return await _client.SubscribedRowAsync(page, _token);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                return null;
            }
        }

        private void Follow(SubscriptionChangeKind kind, string? id)
        {
            switch (kind)
            {
                case SubscriptionChangeKind.Leaving:
                    _leaving.Add(id!);
                    break;
                case SubscriptionChangeKind.Left:
                    _leaving.Remove(id!);
                    _known.RemoveAll(c => c.Id == id);
                    _total = Math.Max(0, _total - 1);
                    break;
                case SubscriptionChangeKind.Stayed:
                case SubscriptionChangeKind.Joined:
                    _leaving.Remove(id!);
                    break;
                case SubscriptionChangeKind.Visited:
                    _known = _known.Select(c => c.HasNew && (id == null || c.Id == id) ? c with { HasNew = false } : c).ToList();
                    break;
            }

            // Read before: the page that opens later reads anyway
            if (kind is SubscriptionChangeKind.Left or SubscriptionChangeKind.Joined && _request > 0) _ = LoadAsync();
            else Changed?.Invoke();
        }

        /// <summary>The order can move between two pages, so a channel can come twice.</summary>
        internal static void Add(IEnumerable<SubscribedChannel> more, List<SubscribedChannel> channels)
        {
            var ids = new HashSet<string>(channels.Select(c => c.Id));
            channels.AddRange(more.Where(c => ids.Add(c.Id)));
        }
    }
}
