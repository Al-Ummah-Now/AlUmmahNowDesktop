using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// The channels of the person who is signed in. The shells build their pages again on every navigation, so what was read
    /// is kept here: the row for as long as the account stays, and each All subscriptions page for as long as it is in the
    /// back stack.
    /// </summary>
    public sealed class ViewerSubscriptionsViewModel
    {
        private readonly IViewerSubscriptionsClient _client;
        private readonly SubscriptionChanges _changes;
        private readonly Navigator _navigator;
        private readonly Localizer _localizer;
        private readonly AppSettings _settings;
        private readonly SettingsStore _store;
        private ConditionalWeakTable<Route, AllSubscriptionsViewModel> _pages = new();
        private CancellationTokenSource _account = new();
        private string? _subject;

        public ViewerSubscriptionsViewModel(IViewerSubscriptionsClient client, SubscriptionChanges changes, Navigator navigator, Localizer localizer,
            AppSettings settings, SettingsStore store)
        {
            _client = client;
            _changes = changes;
            _navigator = navigator;
            _localizer = localizer;
            _settings = settings;
            _store = store;
            Row = new SubscribedChannelsRowViewModel(client, changes, _account.Token);
        }

        /// <summary>The channels above the videos of the Subscriptions page.</summary>
        public SubscribedChannelsRowViewModel Row { get; private set; }

        /// <summary>Who is signed in, before a page is built: nothing of another account stays.</summary>
        public void Use(string? subject)
        {
            if (_subject == subject) return;
            _subject = subject;
            _account.Cancel();
            _account = new CancellationTokenSource();
            _pages = new ConditionalWeakTable<Route, AllSubscriptionsViewModel>();
            Row = new SubscribedChannelsRowViewModel(_client, _changes, _account.Token);
        }

        /// <summary>The page of a place in the back stack: the same one, as it was left, on the way back to it.</summary>
        public AllSubscriptionsViewModel PageOf(Route.AllSubscriptions route) =>
            _pages.GetValue(route, _ => new AllSubscriptionsViewModel(_client, _changes, _localizer, _account.Token));

        public void OpenChannel(SubscribedChannel channel) => _navigator.Push(new Route.Channel(channel.Id));
        public void OpenAll() => _navigator.Push(new Route.AllSubscriptions());
        public void FindChannels() => _navigator.Push(new Route.Explore());

        /// <summary>All subscriptions as a list instead of a grid, on this device.</summary>
        public bool AsList
        {
            get => _settings.SubscriptionsAsList;
            set
            {
                if (_settings.SubscriptionsAsList == value) return;
                _settings.SubscriptionsAsList = value;
                try { _store.Save(_settings); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>A channel's page opened: its videos are not new any more.</summary>
        public async Task VisitedAsync(string channelId)
        {
            if (_subject == null) return;
            _changes.Tell(SubscriptionChangeKind.Visited, channelId);
            try
            {
                await _client.MarkVisitedAsync(channelId, _account.Token);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException or ArgumentException)
            {
                // The mark is extra: it is there again at the next read, and gone after the next visit
            }
        }

        /// <summary>What a screen reader says for a channel: its name and what is going on there.</summary>
        public string Spoken(SubscribedChannel channel)
        {
            var name = channel.DisplayName(_localizer.Language);
            var key = channel.IsLive ? channel.HasNew ? "liveNew" : "live" : channel.HasNew ? "new" : null;
            return key == null ? name : _localizer.Format("viewer.subscriptions.spoken." + key, Localizer.Isolate(name));
        }

        public string CountText(int count) => _localizer.CountNoun(count, "count.channels", compact: false);

        public string SubscribersText(SubscribedChannel channel) =>
            channel.Subscribers is { } count && count > 0 ? _localizer.CountNoun(count, "viewer.card.subscribers") : "";

        public string HandleText(SubscribedChannel channel) => string.IsNullOrEmpty(channel.Handle) ? "" : Localizer.Handle(channel.Handle);

        /// <summary>"Latest video 3 days ago"; empty until the server says when.</summary>
        public string LatestText(SubscribedChannel channel) => channel.LatestVideoAt is { } at
            ? _localizer.Format(channel.HasNew ? "viewer.subscriptions.newVideo" : "viewer.subscriptions.latestVideo", _localizer.RelativeTime(at, Demo.DemoClock.Now)) : "";

        /// <summary>
        /// What the Subscriptions page says under the row when there are no videos: "not subscribed" only when that is known.
        /// Null while the channels are still being read.
        /// </summary>
        public string? EmptyFeedKey => Row.State switch
        {
            LoadState.Loading => null,
            LoadState.Error => "viewer.subscriptions.empty.noVideos",
            _ => Row.HasNone ? "viewer.subscriptions.empty.notSubscribed" : "viewer.subscriptions.empty.noVideosYet",
        };
    }
}
