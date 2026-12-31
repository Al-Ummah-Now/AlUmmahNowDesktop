using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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

        /// <summary>What the viewer blocked: it is not added to a list, also from an answer that was on its way.</summary>
        public ViewerBlocksViewModel? Blocks { get; set; }

        private bool Hides(ViewerSearchItem item) => Blocks?.Hides(item) == true;

        public IViewerCollectionsClient? Collections => _client as IViewerCollectionsClient;

        public IViewerSaves? Saves => _client as IViewerSaves;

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

        public bool CanAdvance(Route.PlaybackQueue queue) => queue.Index + 1 < queue.Items.Count || queue.List.HasMore;

        public async Task<bool> AdvanceAsync(Route.PlaybackQueue queue, CancellationToken token = default)
        {
            if (!ReferenceEquals(_navigator.Current, queue)) return false;
            if (queue.Index + 1 == queue.Items.Count && queue.List.HasMore) await queue.List.LoadMoreAsync(Collections, Browse, Hides);
            if (queue.Index + 1 == queue.Items.Count || !ReferenceEquals(_navigator.Current, queue) || token.IsCancellationRequested) return false;
            _navigator.Replace(queue.At(queue.Index + 1));
            return true;
        }

        /// <summary>Why <see cref="AdvanceAsync"/> did not go on: the end, or only blocked ones as far as it looked.</summary>
        public string StoppedKey(Route.PlaybackQueue queue) => queue.List.HasMore ? "viewer.queue.goOn" : "viewer.queue.end";

        /// <summary>Two Shorts before the end the next ones are read, so that going on never waits.</summary>
        public async Task PrepareAsync(Route.PlaybackQueue queue)
        {
            if (!queue.IsTall || queue.Items.Count - 1 - queue.Index > 2 || !queue.List.HasMore) return;
            try { await queue.List.LoadMoreAsync(Collections, Browse, Hides); }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or JsonException or OperationCanceledException or ArgumentException)
            {
                // Asked again on the way to the next one, which then says so
            }
        }

        /// <summary>
        /// What the viewer blocked leaves the open player and those under the open page. The one that plays goes on, unless
        /// it is a blocked Short itself: then on to the next one that is not, and back when there is none.
        /// </summary>
        /// <param name="videoId">The video that was blocked from, also when the list does not say whose it is.</param>
        public async Task LeaveBlockedAsync(string? videoId = null)
        {
            LeaveUnder();
            if (_navigator.Current is not Route.PlaybackQueue queue) return;
            try
            {
                for (var page = 0; page < 3 && !Stays(queue) && queue.List.HasMore && !queue.Items.Skip(queue.Index + 1).Any(item => !Leaves(item)); page++)
                    await queue.List.LoadMoreAsync(Collections, Browse, Hides);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or JsonException or OperationCanceledException or ArgumentException)
            {
                // With what is there
            }

            // Gone on by hand meanwhile, or to another page: from there
            LeaveUnder();
            if (_navigator.Current is not Route.PlaybackQueue now || !ReferenceEquals(now.List, queue.List)) return;
            var next = Without(now);
            if (ReferenceEquals(next, now)) now.List.Tell();
            else if (next != null) _navigator.Replace(next);
            else if (!_navigator.Back()) _navigator.Start(new Route.Home());

            bool Leaves(ViewerSearchItem item) => Hides(item) || videoId != null && item.Id == videoId;

            // A video that is not a Short plays on, as it does outside a list
            bool Stays(Route.PlaybackQueue player) => !player.IsTall || !Leaves(player.Items[player.Index]);

            // The same player when its video stays, one at the next video when it does not, null when nothing is left
            Route.PlaybackQueue? Without(Route.PlaybackQueue player)
            {
                var kept = Stays(player) ? player.Items[player.Index] : null;
                if (player.List.LeaveOut(player.Index, item => !ReferenceEquals(item, kept) && Leaves(item)) is not { } place) return null;
                if (kept == null) return player.At(place);
                player.StayAt(place);
                return player;
            }

            void LeaveUnder() => _navigator.ChangeUnder(route => route is Route.PlaybackQueue player ? Without(player) : route);
        }

        /// <summary>A guest reports on the website, which asks whether they are a person.</summary>
        public void ReportOnSite(string videoId) => OpenSite("report?type=video&id=" + Uri.EscapeDataString(videoId));

        /// <summary>
        /// A Short that was opened as any other video, from a card or a link that did not say so: the tall player takes its
        /// place. False for another video, and where there is no tall player.
        /// </summary>
        public bool OpensTall(Route.Watch route, Video video)
        {
            if (Collections == null || !ReferenceEquals(_navigator.Current, route)) return false;
            if (route is Route.PlaybackQueue queue)
            {
                var wasTall = queue.IsTall;
                queue.List.Learn(queue.Index, video);
                if (wasTall || !video.IsShort) return false;
                _navigator.Replace(queue.At(queue.Index));
            }
            else if (!video.IsShort) return false;
            else
                _navigator.Replace(Short(new ViewerSearchItem("video", video.Id, video.Title, video.ChannelName.Fallback, true, video.Views, video.ThumbnailUrl,
                    Duration: video.DurationSeconds, PublishedAt: video.PublishedAt, Attribution: video.ChannelName, ChannelId: video.ChannelId, Collaborators: video.Collaborators)));
            return true;
        }

        /// <summary>One Short, and after it the ones that follow it in the list of all.</summary>
        private Route.PlaybackQueue Short(ViewerSearchItem item) =>
            new(_localizer.Text("viewer.nav.shorts"), new[] { item }, 0, true, cursor: item.Id);

        /// <summary>Opens a link to a video or a Short in the app; false for any other, which the browser shows.</summary>
        public bool OpenVideoLink(Uri link, string shortLinkHost)
        {
            if (ShortLinks.Parse(link.AbsoluteUri, _site.Host, shortLinkHost) is not { } parsed) return false;
            if (parsed.Kind == AppLinkKind.Short && Collections != null)
                _navigator.Push(Short(new ViewerSearchItem("video", parsed.IdOrHandle, new LocalizedText(""), null, IsShort: true)));
            else if (parsed.Kind is AppLinkKind.Video or AppLinkKind.Short && parsed.PlaylistId == null)
                _navigator.Push(new Route.Watch(parsed.IdOrHandle, parsed.StartSeconds ?? 0));
            else return false;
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
                        _navigator.Push(Short(item));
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
