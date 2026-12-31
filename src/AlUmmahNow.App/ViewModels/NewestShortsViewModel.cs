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

        public async Task LoadAsync()
        {
            State = LoadState.Loading;
            ViewerSearchPage? page = null;
            try
            {
                page = await _client.ShortsAsync(null, default);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or JsonException or OperationCanceledException)
            {
                // Said below, with a way to try again
            }

            // Another page was opened while this one waited
            if (!ReferenceEquals(_navigator.Current, Route)) return;
            var items = page?.Items.Where(item => item.Id is { Length: > 0 }).ToArray();
            if (items is { Length: > 0 })
            {
                _navigator.Replace(new Route.PlaybackQueue(new LocalizedText(_localizer["viewer.nav.shorts"]), items, 0, shorts: true, cursor: page!.NextCursor));
                return;
            }

            State = page == null ? LoadState.Error : LoadState.Empty;
            Changed?.Invoke();
        }
    }
}
