using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    public sealed record ViewerBrowseRow(string Label, Action? Open, ViewerSearchItem? Item = null);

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

        public ViewerBrowsePageViewModel(Route route, Navigator navigator, ViewerSearchViewModel search,
            ViewerNavigationViewModel navigation, Localizer localizer, CancellationToken token)
        {
            _route = route;
            _navigator = navigator;
            _search = search;
            _navigation = navigation;
            _localizer = localizer;
            _token = token;
        }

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

        public List<ViewerBrowseRow> Rows { get; } = new();
        public bool Loading { get; private set; }
        public bool Failed { get; private set; }
        public bool HasMore => _cursor != null;
        public event Action? Changed;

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
                "live" => "viewer.explore.live",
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
                        Channel ??= await browse.ChannelAsync(channel.Id, _token);
                        var requested = channel.Section ?? Channel.DefaultTab;
                        Section = Channel.Tabs.FirstOrDefault(tab => tab.Id == requested)?.Id ?? Channel.Tabs.FirstOrDefault()?.Id;
                        if (Section is not { } section) return;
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
                            foreach (var group in groups)
                            {
                                var label = group.Title.For(_localizer.Language);
                                if (!string.IsNullOrWhiteSpace(label)) Rows.Add(new ViewerBrowseRow(label, null));
                                foreach (var item in group.Items) Rows.Add(new ViewerBrowseRow(_search.Display(item), () => OpenChannelItem(item), item));
                            }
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
                        result = await _search.Collections!.ShortsAsync(_cursor, _token);
                    else result = await browse.SubscriptionsAsync(_cursor, _token);

                    if (_token.IsCancellationRequested) return;
                    foreach (var item in result.Items)
                    {
                        if ((_route is Route.Playlist or Route.Shorts || Section == "shorts") && item.Id is { Length: > 0 })
                        {
                            var index = _playable.Count;
                            _playable.Add(item);
                            Rows.Add(new ViewerBrowseRow(_search.Display(item), () =>
                                _navigator.Push(new Route.PlaybackQueue(new LocalizedText(Heading), _playable.ToArray(),
                                    index, _route is Route.Shorts || Section == "shorts", (_route as Route.Playlist)?.Id, _cursor)), item));
                        }
                        else Rows.Add(new ViewerBrowseRow(_search.Display(item), () => OpenChannelItem(item), item));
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
                if (!_token.IsCancellationRequested) Changed?.Invoke();
            }
        }
        private void OpenChannelItem(ViewerSearchItem item)
        {
            if (item.Type == "post" && _route is Route.Channel)
            {
                if (!string.IsNullOrWhiteSpace(item.Title.For(_localizer.Language)))
                    _navigator.Push(new Route.ChannelPost(item.Title));
            }
            else _search.Open(item);
        }

    }
}
