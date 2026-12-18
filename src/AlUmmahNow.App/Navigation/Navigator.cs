using System;
using System.Collections.Generic;

namespace AlUmmahNow.App.Navigation
{
    public abstract class Route
    {
        public sealed class Home : Route { }

        public sealed class Watch : Route
        {
            public Watch(string videoId) => VideoId = videoId;
            public string VideoId { get; }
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

        public void Push(Route route)
        {
            _stack.Push(route);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Replace(Route route)
        {
            _stack.Pop();
            _stack.Push(route);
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
