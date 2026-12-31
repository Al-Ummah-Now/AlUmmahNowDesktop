using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.App.ViewModels
{
    public sealed record ViewerDestination(string Label, Action Open, bool Selected = false);

    public sealed class ViewerNavigationViewModel
    {
        private readonly Navigator _navigator;
        private readonly ViewerSearchViewModel _search;
        private readonly IEventsClient _events;
        private readonly bool _shortsPlayer;
        private int _featureRequest;

        /// <param name="shortsPlayer">The app has the tall player: Shorts opens it at the newest one (SH15), not the page of cards.</param>
        public ViewerNavigationViewModel(Navigator navigator, ViewerSearchViewModel search, IEventsClient events, bool shortsPlayer = false)
        {
            _navigator = navigator;
            _search = search;
            _events = events;
            _shortsPlayer = shortsPlayer;
        }

        public bool HasEvents { get; private set; }

        public async Task RefreshFeaturesAsync(CancellationToken token = default)
        {
            var request = ++_featureRequest;
            HasEvents = false;
            try
            {
                var features = await _events.GetViewerFeaturesAsync(token);
                if (request == _featureRequest)
                    HasEvents = features.IsOn(UserFeatures.EventCalendar);
            }
            catch (Exception e) when (e is CatalogException or OperationCanceledException) { }
        }

        public IEnumerable<ViewerDestination> Destinations(bool signedIn)
        {
            yield return Native("home", new Route.Home());
            if (_search.Collections != null) yield return _shortsPlayer ? NewestShorts() : Native("shorts", new Route.Shorts());
            if (_search.Explore != null) yield return Native("explore", new Route.Explore());
            if (signedIn && _search.Browse != null) yield return Native("subscriptions", new Route.Subscriptions());
            if (HasEvents) yield return Native("events", new Route.Events());
            if (signedIn)
            {
                yield return Native("library", new Route.Library());
                if (_search.Collections != null)
                {
                    yield return Collection("history", ViewerCollection.History);
                    yield return Collection("watchLater", ViewerCollection.WatchLater);
                    yield return Collection("liked", ViewerCollection.Liked);
                }
                yield return Web("privacy", "settings/privacy");
            }
            yield return Web("about", "about");
            yield return Web("guidelines", "community-guidelines");
            yield return Web("contact", "contact");
        }

        private ViewerDestination Collection(string label, ViewerCollection kind)
        {
            bool selected = _navigator.Current is Route.Collection route && route.Kind == kind;
            return new ViewerDestination(label, () =>
            {
                if (!selected) _navigator.Push(new Route.Collection(kind));
            }, selected);
        }

        // Pressed again, it goes back to the newest; it is marked in every tall player, wherever that was opened from
        private ViewerDestination NewestShorts() => new("shorts", () => _navigator.Start(new Route.NewestShorts()),
            _navigator.Current is Route.NewestShorts or Route.Shorts or Route.PlaybackQueue { IsShorts: true });

        private ViewerDestination Native(string label, Route route)
        {
            // All subscriptions is a page of Subscriptions: its destination stays marked, and still opens the first one
            if (route is Route.Subscriptions && _navigator.Current is Route.AllSubscriptions)
                return new ViewerDestination(label, () => _navigator.Push(route), true);
            bool selected = _navigator.Current.GetType() == route.GetType();
            return new ViewerDestination(label, () =>
            {
                if (!selected) _navigator.Push(route);
            }, selected);
        }

        private ViewerDestination Web(string label, string path) => new(label, () => _search.OpenSite(path));

        public Task<IReadOnlyList<CalendarEvent>> EventsAsync(CancellationToken token) =>
            _events.ListUpcomingAsync(cancellationToken: token);
    }
}
