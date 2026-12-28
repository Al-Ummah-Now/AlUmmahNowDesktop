using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.Credits;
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
            var changes = new SubscriptionChanges();
            CardActions = client is IViewerCardActions actions ? new ToldCardActions(actions, changes) : null;
            Subscriptions = client is IViewerSubscriptionsClient subscriptions
                ? new ViewerSubscriptionsViewModel(subscriptions, changes, navigator, localizer, settings, store) : null;
        }

        /// <summary>Subscribe, like and comment; the lists of channels follow every subscribe made with it.</summary>
        public IViewerCardActions? CardActions { get; }

        /// <summary>The channels the person is subscribed to; null when the client has none.</summary>
        public ViewerSubscriptionsViewModel? Subscriptions { get; }

        public IViewerCollectionsClient? Collections => _client as IViewerCollectionsClient;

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
            CardSubtitle(item), CardMetadata(item));

        public ViewerExploreViewModel Discovery(CancellationToken token) =>
            new ViewerExploreViewModel(this, _navigator, _localizer, null, token);

        public string NoMatch(string query) => _localizer.Format("viewer.search.noMatch",
            Localizer.Isolate(query.Replace('\n', ' ').Replace('\r', ' ')));

        public string? CardSubtitle(ViewerSearchItem item) => ChannelCredit.Of(item)?.Text(_localizer).Line ?? Channel(item);

        private string? Channel(ViewerSearchItem item) =>
            item.Attribution?.For(_localizer.Language) is { Length: > 0 } localized ? localized : item.Subtitle;

        public string CardMetadata(ViewerSearchItem item) => item.Type == "video"
            ? VideoCardViewModel.Metadata(_localizer, item.Views, item.PublishedAt)
            : _localizer.JoinWrapped(
                item.Count is { } count ? _localizer.CountNoun(count, item.Type == "channel" ? "viewer.card.subscribers" : "viewer.card.videos") : null,
                item.Views is { } views && (views > 0 || item.Type == "live") ? _localizer.Views(views, spellOutMillion: true) : null,
                item.PublishedAt is { } published ? _localizer.RelativeTime(published, Demo.DemoClock.Now) : null);

        public bool CanAdvance(Route.PlaybackQueue queue) => queue.Index + 1 < queue.Items.Count
            || queue.Cursor != null || queue.IsShorts;

        public async Task<bool> AdvanceAsync(Route.PlaybackQueue queue, CancellationToken token = default)
        {
            if (!ReferenceEquals(_navigator.Current, queue)) return false;
            if (queue.Index + 1 < queue.Items.Count)
            {
                _navigator.Replace(queue.At(queue.Index + 1));
                return true;
            }
            if (Collections == null) return false;
            ViewerSearchPage page;
            if (queue.PlaylistId is { } id && queue.Cursor is { } offset)
                page = (await Collections.PlaylistAsync(id, offset, token)).Page;
            else if (queue.IsShorts)
                page = await Collections.ShortsAsync(queue.Cursor ?? queue.VideoId, token);
            else return false;
            if (!ReferenceEquals(_navigator.Current, queue) || token.IsCancellationRequested) return false;
            var items = page.Items.Where(item => item.Id is { Length: > 0 }).ToArray();
            if (items.Length == 0) return false;
            var appended = queue.Items.Concat(items).ToArray();
            _navigator.Replace(new Route.PlaybackQueue(queue.Title, appended, queue.Items.Count, queue.IsShorts,
                queue.PlaylistId, page.NextCursor));
            return true;
        }

        public void OpenChannelLink(Uri link) => _browser.Open(link);

        public void OpenSite(string path) =>
            _browser.Open(new Uri(_site, _localizer.Language + "/" + path));

        public void Open(ViewerSearchItem item)
        {
            if (item.Id is { Length: > 0 } id)
            {
                switch (item.Type)
                {
                    case "video" when item.IsShort && Collections != null:
                        _navigator.Push(new Route.PlaybackQueue(new LocalizedText(_localizer["viewer.nav.shorts"]),
                            new[] { item }, 0, true, cursor: id));
                        return;
                    case "video":
                        _navigator.Push(new Route.Watch(id, item.ResumeSeconds));
                        return;
                    case "playlist" when Collections != null:
                        _navigator.Push(new Route.Playlist(id));
                        return;
                    case "live":
                        _navigator.Push(new Route.Live(id));
                        return;
                }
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
