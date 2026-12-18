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
    public sealed record ViewerBrowseRow(string Label, Action Open);

    public sealed class ViewerBrowsePageViewModel
    {
        private readonly Route _route;
        private readonly Navigator _navigator;
        private readonly ViewerSearchViewModel _search;
        private readonly ViewerNavigationViewModel _navigation;
        private readonly Localizer _localizer;
        private readonly CancellationToken _token;
        private string? _cursor;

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
            var title = tab.Title.For(_localizer.Language);
            if (!string.IsNullOrEmpty(title)) return title;
            return _localizer[tab.Id switch
            {
                "shorts" => "viewer.search.kind.short",
                "playlists" => "viewer.search.kind.playlist",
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
                        result = await browse.ChannelItemsAsync(channel.Id, section, _cursor, _token);
                    }
                    else result = await browse.SubscriptionsAsync(_cursor, _token);

                    if (_token.IsCancellationRequested) return;
                    foreach (var item in result.Items)
                        Rows.Add(new ViewerBrowseRow(_search.Display(item), () => _search.Open(item)));
                    _cursor = result.NextCursor != _cursor ? result.NextCursor : null;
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
    }
}
