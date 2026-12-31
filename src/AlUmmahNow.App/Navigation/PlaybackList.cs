using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Navigation
{
    /// <summary>
    /// The videos a player goes through. Every place in it shares the one list, which grows while it plays: a channel's or
    /// a playlist's own ones first, and after its last Short the Shorts of everyone (wiki AUN-FEED-RANKING, SH21 and SH23).
    /// </summary>
    public sealed class PlaybackList
    {
        private readonly List<ViewerSearchItem> _items;
        private bool _isEnded;

        public PlaybackList(LocalizedText title, IReadOnlyList<ViewerSearchItem> items, bool shorts, string? playlistId, string? channelId, string? cursor)
        {
            Title = title;
            _items = items.ToList();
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

        private bool GoesOnWithShorts => IsShorts || _items[_items.Count - 1].IsShort;

        /// <summary>It is longer, or has an end now.</summary>
        public event Action? Changed;

        /// <summary>The request on its way, which everyone who needs more waits for.</summary>
        private Task? _loading;

        /// <summary>The video's own page says that it is a Short, and the list did not.</summary>
        internal void MarkShort(int index) => _items[index] = _items[index] with { IsShort = true };

        internal Task LoadMoreAsync(IViewerCollectionsClient? collections, IViewerBrowseClient? browse) =>
            _loading is { IsCompleted: false } ? _loading : _loading = ReadAsync(collections, browse);

        private async Task ReadAsync(IViewerCollectionsClient? collections, IViewerBrowseClient? browse)
        {
            var before = _items.Count;
            // A page may hold nothing new (all of it is in the list already)
            for (var page = 0; page < 3 && HasMore && _items.Count == before; page++)
            {
                if (collections == null)
                {
                    _isEnded = true;
                    break;
                }

                var isOwn = PlaylistId != null || ChannelId != null;
                var ownPage = isOwn && Cursor != null && (PlaylistId != null || browse != null);
                var after = isOwn ? null : Cursor;
                var answer = !ownPage ? await collections.ShortsAsync(after ?? _items[_items.Count - 1].Id, default)
                    : PlaylistId != null ? (await collections.PlaylistAsync(PlaylistId, Cursor, default)).Page
                    : await browse!.ChannelItemsAsync(ChannelId!, "shorts", Cursor, default);
                var known = new HashSet<string?>(_items.Select(item => item.Id));
                _items.AddRange(answer.Items.Where(item => item.Id is { Length: > 0 } && known.Add(item.Id)));
                var next = answer.NextCursor is { Length: > 0 } cursor && cursor != Cursor ? cursor : null;
                Cursor = next;
                // Its own ones are over: from here on everyone's
                if (ownPage && next != null) continue;
                PlaylistId = null;
                ChannelId = null;
                if (!ownPage && next == null) _isEnded = true;
            }

            Changed?.Invoke();
        }
    }
}
