using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Navigation
{
    /// <summary>
    /// The videos a player goes through. Every place in it shares the one list, which grows while it plays: a channel's or
    /// a playlist's own ones first, and after its last Short the Shorts of everyone: from the newest after a channel's, else
    /// from where the last one stands (wiki AUN-FEED-RANKING, SH21 and SH23).
    /// </summary>
    public sealed class PlaybackList
    {
        private readonly List<ViewerSearchItem> _items;
        private bool _isEnded;

        /// <summary>The last one that was read, also when it was left out since: the next ones come after it.</summary>
        private ViewerSearchItem _last;

        public PlaybackList(LocalizedText title, IReadOnlyList<ViewerSearchItem> items, bool shorts, string? playlistId, string? channelId, string? cursor)
        {
            Title = title;
            _items = items.ToList();
            _last = _items[_items.Count - 1];
            IsShorts = shorts;
            PlaylistId = playlistId;
            ChannelId = channelId;
            Cursor = cursor;
        }

        public LocalizedText Title { get; }
        public IReadOnlyList<ViewerSearchItem> Items => _items;
        public bool IsShorts { get; }
        public string? PlaylistId { get; private set; }
        public string? ChannelId { get; private set; }

        /// <summary>What to ask the list's own page with; the last Short's id when null in a list of Shorts.</summary>
        public string? Cursor { get; private set; }

        public bool HasMore => !_isEnded && (Cursor != null || GoesOnWithShorts);

        private bool GoesOnWithShorts => IsShorts || _last.IsShort;

        /// <summary>It is longer, or has an end now.</summary>
        public event Action? Changed;

        /// <summary>The request on its way, which everyone who needs more waits for.</summary>
        private Task? _loading;

        /// <summary>The video's own page says more about it than the list did.</summary>
        internal void Learn(int index, Video video)
        {
            var item = _items[index];
            var isLast = ReferenceEquals(item, _last);
            _items[index] = item with
            {
                IsShort = item.IsShort || video.IsShort,
                ChannelId = item.ChannelId ?? video.ChannelId,
                Collaborators = item.Collaborators ?? video.Collaborators,
            };
            if (isLast) _last = _items[index];
        }

        /// <summary>
        /// Takes out what the viewer blocked. Where the one at <paramref name="current"/> is now, or the player goes on: the
        /// next one that stays, else the last; null when none does.
        /// </summary>
        internal int? LeaveOut(int current, Func<ViewerSearchItem, bool> hides)
        {
            var before = _items.Take(current).Count(item => !hides(item));
            var kept = _items.Where(item => !hides(item)).ToArray();
            if (kept.Length == 0) return null;
            _items.Clear();
            _items.AddRange(kept);
            return Math.Min(before, kept.Length - 1);
        }

        internal void Tell() => Changed?.Invoke();

        /// <param name="hides">What the viewer blocked, asked when the answer is there.</param>
        internal Task LoadMoreAsync(IViewerCollectionsClient? collections, IViewerBrowseClient? browse, Func<ViewerSearchItem, bool> hides) =>
            _loading is { IsCompleted: false } ? _loading : _loading = ReadAsync(collections, browse, hides);

        private async Task ReadAsync(IViewerCollectionsClient? collections, IViewerBrowseClient? browse, Func<ViewerSearchItem, bool> hides)
        {
            // Not told by the count: a block takes some out while an answer is on its way
            var hasAdded = false;
            // A page may hold nothing new (all of it is in the list already, or blocked)
            for (var page = 0; page < ViewModels.ShortsPages.Most && HasMore && !hasAdded; page++)
            {
                if (collections == null)
                {
                    _isEnded = true;
                    break;
                }

                var isOwn = PlaylistId != null || ChannelId != null;
                var ownPage = isOwn && Cursor != null && (PlaylistId != null || browse != null);
                var after = isOwn ? null : Cursor;
                var answer = !ownPage ? await collections.ShortsAsync(ChannelId != null ? null : after ?? _last.Id, default)
                    : PlaylistId != null ? (await collections.PlaylistAsync(PlaylistId, Cursor, default)).Page
                    : await browse!.ChannelItemsAsync(ChannelId!, "shorts", Cursor, default);
                var known = new HashSet<string?>(_items.Select(item => item.Id));
                var added = answer.Items.Where(item => item.Id is { Length: > 0 } && !hides(item) && known.Add(item.Id)).ToArray();
                _items.AddRange(added);
                hasAdded = added.Length > 0;
                if (answer.Items.LastOrDefault(item => item.Id is { Length: > 0 }) is { } last) _last = last;
                var next = answer.NextCursor is { Length: > 0 } cursor && cursor != Cursor ? cursor : null;
                Cursor = next;
                // A channel is known until everyone's are read, which begin at the newest after it
                if (ownPage && (next != null || ChannelId != null)) continue;
                // Its own ones are over: from here on everyone's
                PlaylistId = null;
                ChannelId = null;
                if (!ownPage && next == null) _isEnded = true;
            }

            Changed?.Invoke();
        }
    }
}
