using System;
using System.Collections.Generic;

namespace AlUmmahNow.App.Navigation
{
    public abstract class Route
    {
        public sealed class Home : Route { }

        public class Watch : Route
        {
            public Watch(string videoId, double resumeSeconds = 0)
            {
                VideoId = videoId;
                ResumeSeconds = resumeSeconds;
            }
            public double ResumeSeconds { get; }
            public string VideoId { get; }
        }

        /// <summary>A place in a list of videos.</summary>
        public sealed class PlaybackQueue : Watch
        {
            public PlaybackQueue(CoreBridge.LocalizedText title, IReadOnlyList<CoreBridge.ViewerSearchItem> items,
                int index, bool shorts, string? playlistId = null, string? cursor = null, string? channelId = null)
                : this(new PlaybackList(title, items, shorts, playlistId, channelId, cursor), index) { }

            private PlaybackQueue(PlaybackList list, int index) : base(list.Items[index].Id!)
            {
                List = list;
                Index = index;
            }

            public PlaybackList List { get; }
            public CoreBridge.LocalizedText Title => List.Title;
            public IReadOnlyList<CoreBridge.ViewerSearchItem> Items => List.Items;
            public int Index { get; private set; }

            /// <summary>Others left the list: this one plays on, in the place it has now.</summary>
            internal void StayAt(int index) => Index = index;
            public bool IsShorts => List.IsShorts;
            public string? PlaylistId => List.PlaylistId;
            public string? Cursor => List.Cursor;

            /// <summary>This one plays in the tall player: a Short, also in a playlist with other videos.</summary>
            public bool IsTall => IsShorts || Items[Index].IsShort;

            /// <summary>It plays again at its end. In a playlist with other videos only the last one does.</summary>
            public bool Repeats => IsShorts || IsTall && Index + 1 == Items.Count && Cursor == null;

            /// <summary>
            /// At its end it plays again. Also while Comments, More or a dialog is open: what is typed there would be lost
            /// with the player. It goes on at the first end after that.
            /// </summary>
            public bool RepeatsNow(bool isPanelOpen) => Repeats || IsTall && isPanelOpen;

            public PlaybackQueue At(int index) => new PlaybackQueue(List, index);
        }

        public sealed class Collection : Route
        {
            public Collection(CoreBridge.ViewerCollection kind) => Kind = kind;
            public CoreBridge.ViewerCollection Kind { get; }
        }

        public sealed class Playlist : Route
        {
            public Playlist(string id) => Id = id;
            public string Id { get; }
        }

        /// <summary>Every Short as cards: what "See all" opens.</summary>
        public sealed class Shorts : Route { }

        /// <summary>The menu's Shorts: the tall player at the newest one, once that is known.</summary>
        public sealed class NewestShorts : Route { }

        public sealed class ChannelPost : Route
        {
            public ChannelPost(CoreBridge.LocalizedText content, string? pictureUrl = null, DateTimeOffset? publishedAt = null)
            {
                Content = content;
                PictureUrl = pictureUrl;
                PublishedAt = publishedAt;
            }

            public CoreBridge.LocalizedText Content { get; }
            public string? PictureUrl { get; }
            public DateTimeOffset? PublishedAt { get; }
        }

        /// <summary>Everything on air and coming.</summary>
        public sealed class LiveList : Route { }

        public sealed class Search : Route
        {
            public Search(AlUmmahNow.CoreBridge.ViewerSearchQuery query) => Query = query;
            public AlUmmahNow.CoreBridge.ViewerSearchQuery Query { get; }
        }

        public sealed class Explore : Route
        {
            public Explore(string? language = null) => Language = language;
            public string? Language { get; }
        }

        public sealed class Subscriptions : Route { }

        /// <summary>Every channel the person is subscribed to, as a grid or a list.</summary>
        public sealed class AllSubscriptions : Route { }

        public sealed class Events : Route { }
        public sealed class Channel : Route
        {
            public Channel(string id, string? section = null)
            {
                Id = id;
                Section = section;
            }

            public string Id { get; }
            public string? Section { get; }
        }

        public sealed class Settings : Route { }

        /// <summary>Signed-in viewer library (Watch later and personal playlists).</summary>
        public sealed class Library : Route
        {
            public Library(string? openCollectionId = null) => OpenCollectionId = openCollectionId;
            public string? OpenCollectionId { get; }
        }

        public sealed class Live : Route
        {
            public Live(string streamId) => StreamId = streamId;
            public string StreamId { get; }
        }
    }

    /// <summary>A back stack shared by every shell. Each shell renders <see cref="Current"/>.</summary>
    public sealed class Navigator
    {
        private readonly Stack<Route> _stack = new();

        public Navigator() => _stack.Push(new Route.Home());

        public event EventHandler? Changed;

        public Route Current => _stack.Peek();
        public bool CanGoBack => _stack.Count > 1;
        public bool Contains(Route route) => _stack.Contains(route);

        public void Push(Route route)
        {
            _stack.Push(route);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Opens a page with nothing behind it, so without Back.</summary>
        public void Start(Route route)
        {
            _stack.Clear();
            Push(route);
        }

        public void Replace(Route route)
        {
            _stack.Pop();
            _stack.Push(route);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Changes the pages under the open one, which are drawn when the person comes back to them. Null takes one out.</summary>
        internal void ChangeUnder(Func<Route, Route?> change)
        {
            var routes = _stack.ToArray();
            if (routes.Length == 1) return;
            _stack.Clear();
            for (var i = routes.Length - 1; i > 0; i--)
                if (change(routes[i]) is { } route)
                    _stack.Push(route);
            if (_stack.Count == 0) _stack.Push(new Route.Home());
            _stack.Push(routes[0]);
        }

        /// <summary>Closing the floating player must not start another stream underneath it.</summary>
        public void ClosePlayback()
        {
            if (Current is not (Route.Watch or Route.Live)) return;
            do { _stack.Pop(); }
            while (_stack.Count > 0 && Current is Route.Watch or Route.Live);
            if (_stack.Count == 0) _stack.Push(new Route.Home());
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public bool Back()
        {
            if (!CanGoBack) return false;
            _stack.Pop();
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
    }
}
