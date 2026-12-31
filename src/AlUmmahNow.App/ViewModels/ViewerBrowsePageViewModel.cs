using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    public sealed record ViewerBrowseRow(string Label, Action? Open, ViewerSearchItem? Item = null, LiveCardViewModel? Live = null);

    public sealed class ViewerBrowsePageViewModel
    {
        private readonly Route _route;
        private readonly Navigator _navigator;
        private readonly ViewerSearchViewModel _search;
        private readonly ViewerNavigationViewModel _navigation;
        private readonly Localizer _localizer;
        private readonly CancellationToken _token;
        private string? _cursor;
        private LocalizedText? _playlistTitle;
        private readonly List<ViewerSearchItem> _playable = new();
        private bool _follows;

        public ViewerBrowsePageViewModel(Route route, Navigator navigator, ViewerSearchViewModel search,
            ViewerNavigationViewModel navigation, Localizer localizer, CancellationToken token, ILiveClient? live = null)
        {
            _route = route;
            _navigator = navigator;
            _search = search;
            _navigation = navigation;
            _localizer = localizer;
            _token = token;
            if (route is not Route.Channel channel || live == null) return;
            Live = new ChannelLiveViewModel(channel.Id, live, localizer, token);
            Live.Changed += () => _ = OnLiveChangedAsync();
        }

        /// <summary>What is live on the channel; null on the other pages.</summary>
        public ChannelLiveViewModel? Live { get; }

        /// <summary>
        /// The cards at the top of the channel's page: what is on air, on every tab but Live, which has it already. A stream
        /// that the channel's own Home sections show is not there twice.
        /// </summary>
        public IReadOnlyList<LiveCardViewModel> LiveNow
        {
            get
            {
                if (Live == null || Section is null or LiveTab) return Array.Empty<LiveCardViewModel>();
                // Home says first what its own sections have
                if (Section == "home" && Loading && Rows.Count == 0) return Array.Empty<LiveCardViewModel>();
                return Live.OnAir.Where(card => Rows.All(row => row.Live?.Id != card.Id)).ToList();
            }
        }

        /// <summary>The channel's tabs; Live is one only while there is something in it, of the channel's own or credited, or while it is open.</summary>
        public IReadOnlyList<ViewerChannelTab> Tabs =>
            Channel?.Tabs.Where(tab => tab.Id != LiveTab || tab.HasCollaborations || (Live != null && (!Live.IsEmpty || Section == LiveTab))).ToList()
            ?? (IReadOnlyList<ViewerChannelTab>)Array.Empty<ViewerChannelTab>();

        /// <summary>The groups of the Live tab, each with the words above it.</summary>
        public IReadOnlyList<(string TitleKey, IReadOnlyList<LiveCardViewModel> Cards)> LiveGroups =>
            Live == null || Section != LiveTab
                ? Array.Empty<(string, IReadOnlyList<LiveCardViewModel>)>()
                : new[] { ("live.onAir", Live.OnAir), ("live.coming", Live.Coming), ("live.past", Live.Past) }.Where(g => g.Item2.Count > 0).ToArray();

        public void OpenLive(LiveCardViewModel card) => _navigator.Push(new Route.Live(card.Id));

        private const string LiveTab = "live";

        public ViewerChannel? Channel { get; private set; }
        public string Heading => _route switch
        {
            Route.Channel => Channel?.Channel.Title.For(_localizer.Language) ?? _localizer["viewer.nav.channel"],
            Route.Events => _localizer["viewer.nav.events"],
            Route.Shorts => _localizer["viewer.nav.shorts"],
            Route.Playlist => _playlistTitle?.For(_localizer.Language) ?? _localizer["viewer.search.kind.playlist"],
            Route.Collection { Kind: ViewerCollection.History } => _localizer["viewer.nav.history"],
            Route.Collection { Kind: ViewerCollection.Liked } => _localizer["viewer.nav.liked"],
            Route.Collection => _localizer["viewer.nav.watchLater"],
            _ => _localizer["viewer.nav.subscriptions"],
        };

        /// <summary>The same words for the player, in every language there is.</summary>
        private LocalizedText QueueTitle => _route is Route.Channel ? Channel?.Channel.Title ?? _localizer.Text("viewer.nav.channel")
            : _route is Route.Playlist ? _playlistTitle ?? _localizer.Text("viewer.search.kind.playlist") : _localizer.Text("viewer.nav.shorts");

        public List<ViewerBrowseRow> Rows { get; } = new();
        public bool Loading { get; private set; }
        public bool Failed { get; private set; }
        public bool HasMore => _cursor != null;

        /// <summary>
        /// The button for more. Shorts come by themselves on scrolling, but not after an answer without any: then the page
        /// did not grow, and nothing would ask again.
        /// </summary>
        public bool ShowsMore => HasMore && !Loading && (!IsShorts || !_hasGrown);

        /// <summary>Asks for more by itself near the end of the page.</summary>
        public bool LoadsAtEnd => IsShorts && HasMore && !Loading && !Failed && _hasGrown;

        private bool _hasGrown;

        /// <summary>Every row is a Short: tall cards, and more of them on scrolling.</summary>
        public bool IsShorts => _route is Route.Shorts || Section == "shorts";
        public event Action? Changed;

        /// <summary>What is live is other than before; the page's rows are the same.</summary>
        public event Action? LiveChanged;

        public string? Section { get; private set; }

        public string TabLabel(ViewerChannelTab tab)
        {
            if (tab.Id == "shorts") return _localizer["viewer.nav.shorts"];
            var title = tab.Title.For(_localizer.Language);
            if (!string.IsNullOrEmpty(title)) return title;
            return _localizer[tab.Id switch
            {
                "playlists" => "viewer.search.kind.playlist",
                "home" => "viewer.nav.home",
                "about" => "viewer.nav.about",
                "live" => "live.title",
                "community" => "viewer.search.kind.post",
                "channels" => "viewer.search.kind.channel",
                _ => "viewer.search.kind.video"
            }];
        }

        public async Task LoadAsync()
        {
            if (_token.IsCancellationRequested || Loading) return;
            Loading = true;
            Failed = false;
            Changed?.Invoke();
            var before = Rows.Count;
            try
            {
                if (_route is Route.Events)
                {
                    var events = await _navigation.EventsAsync(_token);
                    if (_token.IsCancellationRequested) return;
                    foreach (var item in events)
                    {
                        if (string.IsNullOrEmpty(item.StreamId)) continue;
                        var date = DateTimeOffset.TryParse(item.ScheduledStartAt, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal, out var time) ? _localizer.DateTime(time) : null;
                        Rows.Add(new ViewerBrowseRow(_localizer.JoinWrapped(item.Title, item.LocalizedChannelName(_localizer.Language), date),
                            () => _navigator.Push(new Route.Live(item.StreamId))));
                    }
                }
                else
                {
                    var browse = _search.Browse!;
                    ViewerSearchPage result;
                    if (_route is Route.Channel channel)
                    {
                        if (Channel == null)
                        {
                            Channel = await browse.ChannelAsync(channel.Id, _token);
                            if (!_token.IsCancellationRequested && _search.Subscriptions is { } subscriptions && Channel.Channel.Id is { } visited)
                                _ = subscriptions.VisitedAsync(visited);
                        }

                        var requested = channel.Section ?? Channel.DefaultTab;
                        if (Live != null && !_follows)
                        {
                            _follows = true;
                            var live = FollowLiveAsync(Live);
                            // The channel's page starts on Live only while there is something there
                            if (channel.Section == null && requested == LiveTab) await live;
                            if (_token.IsCancellationRequested) return;
                        }

                        Section = (Tabs.FirstOrDefault(tab => tab.Id == requested) ?? (channel.Section == LiveTab && Live != null ? Channel.Tabs.FirstOrDefault(tab => tab.Id == LiveTab) : null)
                            ?? Tabs.FirstOrDefault())?.Id;
                        if (Section is not { } section || section == LiveTab) return;
                        if (section == "about")
                        {
                            var details = await _search.Collections!.ChannelAboutAsync(channel.Id, _token);
                            if (_token.IsCancellationRequested) return;
                            var about = details.Description.For(_localizer.Language);
                            if (!string.IsNullOrWhiteSpace(about)) Rows.Add(new ViewerBrowseRow(about, null));
                            if (!string.IsNullOrWhiteSpace(details.Location)) Rows.Add(new ViewerBrowseRow(details.Location!, null));
                            if (DateTimeOffset.TryParse(details.Joined, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var joined))
                                Rows.Add(new ViewerBrowseRow(_localizer.Format("viewer.channel.joined", _localizer.Date(joined)), null));
                            if (details.Views is { } views && views > 0)
                                Rows.Add(new ViewerBrowseRow(_localizer.Views(views, spellOutMillion: true), null));
                            foreach (var link in details.Links)
                                Rows.Add(new ViewerBrowseRow(link.Title, () => _search.OpenChannelLink(link.Url)));
                            return;
                        }
                        if (section == "home" && _search.Collections is { } layout)
                        {
                            var groups = await layout.ChannelHomeAsync(channel.Id, _token);
                            if (_token.IsCancellationRequested) return;
                            Rows.AddRange(HomeRows(groups));
                            return;
                        }
                        result = await browse.ChannelItemsAsync(channel.Id, section, _cursor, _token);
                    }
                    else if (_route is Route.Collection collection)
                        result = await _search.Collections!.CollectionAsync(collection.Kind, _cursor, _token);
                    else if (_route is Route.Playlist playlist)
                    {
                        var page = await _search.Collections!.PlaylistAsync(playlist.Id, _cursor, _token);
                        _playlistTitle = page.Title;
                        result = page.Page;
                    }
                    else if (_route is Route.Shorts)
                        result = await ShortsPages.NextAsync(_search.Collections!, _cursor, _token);
                    else result = await browse.SubscriptionsAsync(_cursor, _token);

                    if (_token.IsCancellationRequested) return;
                    foreach (var item in result.Items)
                    {
                        if ((_route is Route.Playlist || IsShorts) && item.Id is { Length: > 0 })
                        {
                            var index = _playable.Count;
                            _playable.Add(item);
                            Rows.Add(new ViewerBrowseRow(_search.Display(item), () =>
                                _navigator.Push(new Route.PlaybackQueue(QueueTitle, _playable.ToArray(),
                                    index, IsShorts, (_route as Route.Playlist)?.Id, _cursor, (_route as Route.Channel)?.Id)), item));
                        }
                        else Rows.Add(Row(item));
                    }
                    _cursor = !string.IsNullOrEmpty(result.NextCursor) && result.NextCursor != _cursor ? result.NextCursor : null;
                }
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException or ArgumentException)
            {
                Failed = true;
            }
            finally
            {
                Loading = false;
                _hasGrown = Rows.Count > before;
                if (!_token.IsCancellationRequested) Changed?.Invoke();
            }
        }

        /// <summary>The words for a page without anything: on Subscriptions what is known about the channels, null while it is not.</summary>
        public string? EmptyKey => _route is Route.Subscriptions && _search.Subscriptions is { } subscriptions ? subscriptions.EmptyFeedKey : "viewer.nav.empty";

        /// <summary>Everything again, in place: what is shown stays until the answer is there.</summary>
        public async Task RefreshAsync()
        {
            if (Loading || _token.IsCancellationRequested) return;
            if (_route is Route.Subscriptions && !Failed)
            {
                await Task.WhenAll(_search.Subscriptions?.Row.LoadAsync() ?? Task.CompletedTask, ReloadFeedAsync());
                return;
            }

            if (Failed || Channel == null)
            {
                await LoadAsync();
                return;
            }

            await Task.WhenAll(Live?.LoadAsync() ?? Task.CompletedTask, ReloadHomeAsync());
        }

        private async Task ReloadFeedAsync()
        {
            try
            {
                var page = await _search.Browse!.SubscriptionsAsync(null, _token);
                if (_token.IsCancellationRequested || Loading) return;
                Rows.Clear();
                Rows.AddRange(page.Items.Select(Row));
                _cursor = string.IsNullOrEmpty(page.NextCursor) ? null : page.NextCursor;
                Changed?.Invoke();
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                // What is shown stays, as after a failed refresh
            }
        }

        private async Task FollowLiveAsync(ChannelLiveViewModel live)
        {
            await live.LoadAsync();
            _ = live.FollowAsync();
        }

        private async Task OnLiveChangedAsync()
        {
            if (_token.IsCancellationRequested) return;
            LiveChanged?.Invoke();
            // The channel's own live sections are of the page's first read: what ended or began since is not in them
            var shown = Rows.Where(row => row.Live is { IsOnAir: true }).Select(row => row.Live!.Id).ToList();
            var onAir = Live!.OnAir.Select(card => card.Id).ToList();
            if (shown.Any(id => !onAir.Contains(id)) || Rows.Any(row => row.Live is { IsOnAir: false } card && onAir.Contains(card.Id)))
                await ReloadHomeAsync();
        }

        private async Task ReloadHomeAsync()
        {
            if (Loading || Section != "home" || _route is not Route.Channel channel || _search.Collections is not { } layout) return;
            try
            {
                var rows = HomeRows(await layout.ChannelHomeAsync(channel.Id, _token));
                if (_token.IsCancellationRequested || Loading) return;
                Rows.Clear();
                Rows.AddRange(rows);
                Changed?.Invoke();
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
            {
                // What is shown stays, as after a failed refresh
            }
        }

        private List<ViewerBrowseRow> HomeRows(IReadOnlyList<ViewerChannelSection> groups)
        {
            var rows = new List<ViewerBrowseRow>();
            foreach (var group in groups)
            {
                var label = group.Title.For(_localizer.Language);
                if (string.IsNullOrWhiteSpace(label) && group.Kind is { } kind && SectionKinds.Contains(kind)) label = _localizer["viewer.channel.section." + kind];
                if (!string.IsNullOrWhiteSpace(label)) rows.Add(new ViewerBrowseRow(label, null));
                rows.AddRange(group.Items.Select(Row));
            }

            return rows;
        }

        /// <summary>The sections that have words of their own; a newer server's unknown one is shown without.</summary>
        private static readonly HashSet<string> SectionKinds = new()
        {
            "channel_spotlight", "featured_videos", "recent_uploads", "popular_uploads", "shorts", "shorts_popular", "live_streams", "live_streams_past",
            "liked_videos", "single_playlist", "multiple_playlists", "created_playlists", "featured_channels", "subscribed_channels", "community_posts", "collaborations",
        };

        private ViewerBrowseRow Row(ViewerSearchItem item)
        {
            if (item.Live is not { } stream) return new ViewerBrowseRow(_search.Display(item), () => OpenChannelItem(item), item);
            var card = new LiveCardViewModel(stream, _localizer);
            return new ViewerBrowseRow(card.Label, () => OpenLive(card), item, card);
        }

        private void OpenChannelItem(ViewerSearchItem item)
        {
            if (item.Type == "post" && _route is Route.Channel)
                _navigator.Push(new Route.ChannelPost(item.Title, item.ThumbnailUrl, item.PublishedAt));
            else _search.Open(item);
        }

    }
}
