using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    public sealed class ViewerSearchViewModel
    {
        private readonly IViewerSearchClient _client;
        private readonly AppSettings _settings;
        private readonly SettingsStore _store;
        private readonly Navigator _navigator;
        private readonly Localizer _localizer;
        private readonly Uri _site;
        private readonly IBrowserLauncher _browser;

        public ViewerSearchViewModel(IViewerSearchClient client, AppSettings settings, SettingsStore store,
            Navigator navigator, Localizer localizer, Uri site, IBrowserLauncher browser)
        {
            _client = client;
            _settings = settings;
            _store = store;
            _navigator = navigator;
            _localizer = localizer;
            _site = site;
            _browser = browser;
        }

        public IDiscoveryHomeClient? DiscoveryHome => _client as IDiscoveryHomeClient;

        public IViewerBrowseClient? Browse => _client as IViewerBrowseClient;

        public IViewerExploreClient? Explore => _client as IViewerExploreClient;

        public IReadOnlyList<string> Recent => (IReadOnlyList<string>?)_settings.ViewerRecentSearches ?? Array.Empty<string>();

        public void ClearRecent()
        {
            _settings.ViewerRecentSearches = null;
            SaveHistory();
        }

        public void Submit(string text)
        {
            text = text.Trim();
            if (text.Length == 0) return;
            if (text.Length > 200) text = text.Substring(0, 200);
            _settings.ViewerRecentSearches = new[] { text }
                .Concat(Recent.Where(q => !string.Equals(q, text, StringComparison.OrdinalIgnoreCase))).Take(12).ToList();
            SaveHistory();
            _navigator.Push(new Route.Search(new ViewerSearchQuery(text)));
        }

        private void SaveHistory()
        {
            try { _store.Save(_settings); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public Task<ViewerSearchPage> LoadAsync(ViewerSearchQuery query, CancellationToken cancellationToken) =>
            _client.SearchAsync(query, cancellationToken);

        public async Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken)
        {
            text = text.Trim();
            if (text.Length == 0)
                return Recent.Select(q => new ViewerSearchItem("query", null, new LocalizedText(q), null)).ToArray();

            await Task.Delay(250, cancellationToken);
            try { return await _client.SuggestAsync(text, cancellationToken); }
            catch (CatalogException) { return Array.Empty<ViewerSearchItem>(); }
        }

        public string Display(ViewerSearchItem item) => _localizer.JoinWrapped(item.Title.For(_localizer.Language),
            item.Type is "video" or "channel" or "playlist" or "post" ? _localizer["viewer.search.kind." + (item.IsShort ? "short" : item.Type)] : null,
            item.Subtitle, item.Views is { } views ? _localizer.Views(views, spellOutMillion: true) : null);

        public void OpenSite(string path) =>
            _browser.Open(new Uri(_site, _localizer.Language + "/" + path));

        public void Open(ViewerSearchItem item)
        {
            if (item.Id is { } id && item.Type == "video")
            {
                _navigator.Push(new Route.Watch(id));
                return;
            }

            if (item.Type == "channel" && item.Id is { Length: > 0 } channelId && Browse != null)
            {
                _navigator.Push(new Route.Channel(channelId));
                return;
            }

            var section = item.Type switch { "channel" => "channels", "playlist" => "playlist", "post" => "post", _ => null };
            if (section != null && !string.IsNullOrEmpty(item.Id) && item.Id is not ("." or ".."))
                OpenSite(section + "/" + Uri.EscapeDataString(item.Id!));
            else
                Submit(item.Title.Fallback);
        }
    }
}
