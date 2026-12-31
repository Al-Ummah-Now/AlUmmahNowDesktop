using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// The menu's Shorts (wiki AUN-FEED-RANKING, SH15): reads the newest ones and gives its place to the tall player at
    /// the first. It is a page only while it waits, and when there is nothing to play.
    /// </summary>
    public sealed class NewestShortsViewModel
    {
        private readonly IViewerCollectionsClient _client;
        private readonly Navigator _navigator;
        private readonly Localizer _localizer;

        public NewestShortsViewModel(Route.NewestShorts route, IViewerCollectionsClient client, Navigator navigator, Localizer localizer)
        {
            Route = route;
            _client = client;
            _navigator = navigator;
            _localizer = localizer;
        }

        public Route.NewestShorts Route { get; }
        public LoadState State { get; private set; } = LoadState.Loading;

        /// <summary>The answer is not a player: the page says so.</summary>
        public event Action? Changed;

        /// <summary>The page is drawn: it asks, also again when it was left before the answer came.</summary>
        public Task ShownAsync() => State == LoadState.Loading ? LoadAsync() : Task.CompletedTask;

        /// <summary>The one request on its way, which everyone who asks meanwhile waits for.</summary>
        public Task LoadAsync() => _asking is { IsCompleted: false } ? _asking : _asking = ReadAsync();

        private Task? _asking;

        private async Task ReadAsync()
        {
            State = LoadState.Loading;
            ViewerSearchPage? page = null;
            try
            {
                page = await ShortsPages.NextAsync(_client, null, default);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or JsonException or OperationCanceledException)
            {
                // Said below, with a way to try again
            }

            var items = page?.Items.Where(item => item.Id is { Length: > 0 }).ToArray();
            if (items is { Length: > 0 })
            {
                // Another page was opened while this one waited: it goes on when the person comes back
                if (ReferenceEquals(_navigator.Current, Route))
                    _navigator.Replace(new Route.PlaybackQueue(_localizer.Text("viewer.nav.shorts"), items, 0, shorts: true, cursor: page!.NextCursor));
                return;
            }

            State = page == null ? LoadState.Error : LoadState.Empty;
            Changed?.Invoke();
        }
    }
}
