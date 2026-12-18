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

        public ViewerNavigationViewModel(Navigator navigator, ViewerSearchViewModel search, IEventsClient events)
        {
            _navigator = navigator;
            _search = search;
            _events = events;
        }

        public bool HasEvents { get; private set; }

        public async Task RefreshFeaturesAsync(CancellationToken token = default)
        {
            HasEvents = false;
            try { HasEvents = (await _events.GetViewerFeaturesAsync(token)).IsOn(UserFeatures.EventCalendar); }
            catch (Exception e) when (e is CatalogException or OperationCanceledException) { }
        }

        public IEnumerable<ViewerDestination> Destinations(bool signedIn)
        {
            yield return Native("home", new Route.Home());
            if (_search.Explore != null) yield return Native("explore", new Route.Explore());
            if (signedIn && _search.Browse != null) yield return Native("subscriptions", new Route.Subscriptions());
            if (HasEvents) yield return Native("events", new Route.Events());
            if (signedIn)
            {
                yield return Native("library", new Route.Library());
                yield return Web("history", "history");
                yield return Web("watchLater", "library/watch-later");
                yield return Web("liked", "library/liked");
                yield return Web("privacy", "settings/privacy");
            }
            yield return Web("about", "about");
            yield return Web("guidelines", "community-guidelines");
            yield return Web("contact", "contact");
        }

        private ViewerDestination Native(string label, Route route)
        {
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
