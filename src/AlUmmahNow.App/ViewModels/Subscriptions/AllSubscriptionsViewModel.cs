using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>All subscriptions: every channel, searched, filtered and ordered by the server.</summary>
    public sealed class AllSubscriptionsViewModel
    {
        private sealed record Gone(SubscribedChannel Channel, int Index, EndedSubscription Ended);

        private readonly IViewerSubscriptionsClient _client;
        private readonly SubscriptionChanges _changes;
        private readonly Localizer _localizer;
        private readonly CancellationToken _token;
        private readonly TimeSpan _typing;
        private readonly HashSet<string> _leaving = new();
        private List<SubscribedChannel> _known = new();
        private SubscriptionCounts? _counts;
        private int _total;
        private int _page;
        private int _request;
        private int _asking;
        /// <summary>The question the list on screen answers.</summary>
        private SubscribedChannelsQuery? _answered;
        private Gone? _undoable;

        /// <param name="typing">How long to wait for the next letter of a search.</param>
        public AllSubscriptionsViewModel(IViewerSubscriptionsClient client, SubscriptionChanges changes, Localizer localizer,
            CancellationToken token = default, TimeSpan? typing = null)
        {
            _client = client;
            _changes = changes;
            _localizer = localizer;
            _token = token;
            _typing = typing ?? TimeSpan.FromMilliseconds(300);
            changes.Told += Follow;
            token.Register(() => changes.Told -= Follow);
        }

        public event Action? Changed;

        public SubscribedChannelsQuery Query { get; private set; } = new();
        public LoadState State { get; private set; } = LoadState.Loading;

        /// <summary>Another question is being asked while the last answer is still shown.</summary>
        public bool IsLoading { get; private set; }
        public bool HasMore { get; private set; }
        public bool IsLoadingMore { get; private set; }
        public bool MoreFailed { get; private set; }

        /// <summary>The words for an unsubscribe, its Undo or "mark all as seen" that did not go through; null for none.</summary>
        public string? FailureKey { get; private set; }

        /// <summary>The last channel unsubscribed from here, until it is put back or the offer is closed.</summary>
        public SubscribedChannel? Undoable => _undoable?.Channel;

        /// <summary>How far down the page was, for the way back to it.</summary>
        public double Scroll { get; set; }

        /// <summary>The channel that was opened from here: it has the focus on the way back.</summary>
        public string? OpenedId { get; set; }

        public IReadOnlyList<SubscribedChannel> Channels => _known.Where(c => !_leaving.Contains(c.Id)).ToList();

        /// <summary>How many each filter has. Null when the server only has the plain list.</summary>
        public SubscriptionCounts? Counts
        {
            get
            {
                if (_counts is not { } counts) return null;
                var leaving = _known.Where(c => _leaving.Contains(c.Id)).ToList();
                return new SubscriptionCounts(Math.Max(0, counts.All - leaving.Count), Math.Max(0, counts.New - leaving.Count(c => c.HasNew)),
                    Math.Max(0, counts.Live - leaving.Count(c => c.IsLive)));
            }
        }

        /// <summary>Every subscription, whatever is searched for; null until it is known.</summary>
        public int? Count => Counts?.All ?? (State == LoadState.Content ? Math.Max(0, _total - _leaving.Count) : null);

        /// <summary>Search, filters and an order can be asked for.</summary>
        public bool CanAsk => Counts != null || State == LoadState.Loading || Query.IsNarrowed;

        public bool IsEmpty => State == LoadState.Content && !IsLoading && !HasMore && Channels.Count == 0;

        /// <summary>Nothing at all, not only nothing that matches.</summary>
        public bool HasNone => IsEmpty && (Count ?? 0) == 0;

        /// <summary>Why the list is empty when there are subscriptions.</summary>
        public string EmptyKey => Query.Text.Length > 0 ? "viewer.subscriptions.noneFound" : Query.Filter switch
        {
            SubscriptionFilter.Live => "viewer.subscriptions.noneLive",
            SubscriptionFilter.New => "viewer.subscriptions.noneNew",
            // Every channel is one that cannot be shown
            _ => "viewer.subscriptions.noneShown",
        };

        /// <summary>The page is there: read it the first time or in another language, and leave it as it is on the way back.</summary>
        public Task OpenAsync()
        {
            Query = Query with { Language = _localizer.Language };
            return _answered == Query ? Task.CompletedTask : LoadAsync();
        }

        /// <summary>One question for a word, not one for each letter.</summary>
        public async Task SearchAsync(string text)
        {
            text = text.Trim();
            if (text == Query.Text) return;
            Query = Query with { Text = text };
            var mine = ++_asking;
            try
            {
                await Task.Delay(_typing, _token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (mine == _asking && _answered != Query) await LoadAsync();
        }

        public Task FilterAsync(SubscriptionFilter filter) => AskAsync(Query with { Filter = filter });
        public Task SortAsync(SubscriptionSort sort) => AskAsync(Query with { Sort = sort });

        /// <summary>Ends the search and the filter, for a list that has nothing for them.</summary>
        public Task ShowAllAsync() => AskAsync(Query with { Text = "", Filter = SubscriptionFilter.All });

        private Task AskAsync(SubscribedChannelsQuery query)
        {
            if (query == Query && _answered == query) return Task.CompletedTask;
            Query = query;
            _asking++;
            return LoadAsync();
        }

        /// <summary>Reads from the start. What is shown stays until the answer.</summary>
        public async Task LoadAsync()
        {
            var mine = ++_request;
            var asked = Query;
            IsLoading = true;
            IsLoadingMore = false;
            if (State == LoadState.Error) State = LoadState.Loading;
            Changed?.Invoke();
            var answer = await ReadAsync(asked, 1);
            if (mine != _request || _token.IsCancellationRequested) return;
            IsLoading = false;
            if (answer != null)
            {
                _known = new List<SubscribedChannel>();
                Take(answer, 1);
                _answered = asked;
                State = LoadState.Content;
            }
            // The list for the same question stays; one for another would be wrong
            else if (_answered != asked) State = LoadState.Error;

            Changed?.Invoke();
            // Every channel of the first page is one that cannot be shown
            if (answer != null && HasMore && Channels.Count == 0) await LoadMoreAsync();
        }

        public async Task LoadMoreAsync()
        {
            if (State != LoadState.Content || !HasMore || IsLoading || IsLoadingMore) return;
            IsLoadingMore = true;
            MoreFailed = false;
            Changed?.Invoke();
            var mine = _request;
            var before = Channels.Count;
            do
            {
                var page = _page + 1;
                var answer = await ReadAsync(_answered!, page);
                if (mine != _request || _token.IsCancellationRequested) return;
                if (answer == null)
                {
                    MoreFailed = true;
                    break;
                }

                Take(answer, page);
            }
            while (HasMore && Channels.Count == before);

            IsLoadingMore = false;
            Changed?.Invoke();
        }

        private async Task<SubscribedChannelsPage?> ReadAsync(SubscribedChannelsQuery query, int page)
        {
            try
            {
                return await _client.SubscribedChannelsAsync(query, page, _token);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                return null;
            }
        }

        private void Take(SubscribedChannelsPage answer, int page)
        {
            SubscribedChannelsRowViewModel.Add(answer.Channels, _known);
            _total = answer.Total;
            _counts = answer.Counts;
            _page = page;
            HasMore = answer.HasMore;
            MoreFailed = false;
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
                    Remove(id!);
                    break;
                case SubscriptionChangeKind.Stayed:
                    _leaving.Remove(id!);
                    break;
                case SubscriptionChangeKind.Joined:
                    _leaving.Remove(id!);
                    // Put back here by Undo, it is in its place already
                    if (_request > 0 && _known.All(c => c.Id != id))
                    {
                        _ = LoadAsync();
                        return;
                    }

                    break;
                case SubscriptionChangeKind.Visited:
                    var seen = _known.Count(c => c.HasNew && (id == null || c.Id == id));
                    _known = _known.Select(c => c.HasNew && (id == null || c.Id == id) ? c with { HasNew = false } : c).ToList();
                    if (_counts != null) _counts = _counts with { New = Math.Max(0, _counts.New - seen) };
                    break;
            }

            Changed?.Invoke();
            // The last channel of this page left, and there are others
            if (kind == SubscriptionChangeKind.Left && State == LoadState.Content && Channels.Count == 0 && HasMore) _ = LoadAsync();
        }

        private void Remove(string id)
        {
            _total = Math.Max(0, _total - 1);
            var index = _known.FindIndex(c => c.Id == id);
            var channel = index < 0 ? null : _known[index];
            if (_counts != null)
                _counts = new SubscriptionCounts(Math.Max(0, _counts.All - 1), Math.Max(0, _counts.New - (channel?.HasNew == true ? 1 : 0)),
                    Math.Max(0, _counts.Live - (channel?.IsLive == true ? 1 : 0)));
            if (channel == null) return;
            _known.RemoveAt(index);
            // The server's later pages move up by one, so the last page read is read again before the next
            _page = Math.Max(0, _page - 1);
        }

        private void Put(SubscribedChannel channel, int index)
        {
            if (_known.Any(c => c.Id == channel.Id)) return;
            _known.Insert(Math.Min(index, _known.Count), channel);
            _total++;
            if (_counts != null)
                _counts = new SubscriptionCounts(_counts.All + 1, _counts.New + (channel.HasNew ? 1 : 0), _counts.Live + (channel.IsLive ? 1 : 0));
        }

        public async Task UnsubscribeAsync(SubscribedChannel channel)
        {
            FailureKey = null;
            _undoable = null;
            var index = _known.FindIndex(c => c.Id == channel.Id);
            try
            {
                var ended = await _changes.LeavingAsync(channel.Id, () => _client.UnsubscribeAsync(channel.Id, _token));
                _undoable = new Gone(channel, index < 0 ? _known.Count : index, ended);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                FailureKey = "viewer.subscriptions.unsubscribeFailed";
            }

            Changed?.Invoke();
        }

        /// <summary>Subscribes again, and puts the channel back where it was.</summary>
        public async Task UndoAsync()
        {
            if (_undoable is not { } gone) return;
            _undoable = null;
            Put(gone.Channel, gone.Index);
            Changed?.Invoke();
            try
            {
                await _client.ResubscribeAsync(gone.Ended, _token);
                _changes.Tell(SubscriptionChangeKind.Joined, gone.Channel.Id);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                Remove(gone.Channel.Id);
                FailureKey = "viewer.subscriptions.undoFailed";
                Changed?.Invoke();
            }
        }

        public void CloseNotice()
        {
            _undoable = null;
            FailureKey = null;
            Changed?.Invoke();
        }

        public async Task MarkAllSeenAsync()
        {
            FailureKey = null;
            try
            {
                await _client.MarkVisitedAsync(null, _token);
                _changes.Tell(SubscriptionChangeKind.Visited, null);
                await LoadAsync();
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                FailureKey = "viewer.subscriptions.markSeenFailed";
                Changed?.Invoke();
            }
        }

        /// <summary>
        /// How many of <paramref name="shown"/> can stay on screen when the list is <paramref name="now"/>: all of them when
        /// only more were added after them, which keeps the focus and the place; else none.
        /// </summary>
        public static int Kept(IReadOnlyList<SubscribedChannel> shown, IReadOnlyList<SubscribedChannel> now) =>
            shown.Count <= now.Count && shown.SequenceEqual(now.Take(shown.Count)) ? shown.Count : 0;
    }
}
