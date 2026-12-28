using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.Credits
{
    /// <summary>One channel in "Channels in this video", with its own subscription.</summary>
    public sealed partial class CreditedChannelRow : ObservableObject
    {
        private readonly CreditedChannelsViewModel _list;
        private readonly Localizer _localizer;

        /// <summary>null until it is known.</summary>
        [ObservableProperty] private bool? _isSubscribed;
        [ObservableProperty] private long? _subscribers;
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private bool _failed;

        internal CreditedChannelRow(CreditedChannel channel, CreditedChannelsViewModel list, Localizer localizer)
        {
            Channel = channel;
            _list = list;
            _localizer = localizer;
            _subscribers = channel.Subscribers;
        }

        public CreditedChannel Channel { get; }
        public string Name => Channel.Name(_localizer.Language);
        public string Letter => Initials.FirstLetter(Name);
        public bool HasChannel => Channel.Id.Length > 0;
        public bool CanOpen => HasChannel && _list.CanOpen;

        /// <summary>The viewer's own: named so in place of Subscribe.</summary>
        public bool IsOwn => HasChannel && _list.Owns(Channel.Id);
        public bool CanSubscribe => HasChannel && !IsOwn && _list.CanSubscribe(Channel.Id);
        public string SubscribersText => !_list.NamesOnly && Subscribers is { } count ? _localizer.CountNoun(count, "viewer.card.subscribers") : "";
        public string SubscribeText => _localizer[IsSubscribed == true ? "viewer.card.subscribed" : "viewer.card.subscribe"];

        /// <summary>Subscribe with whom, for a screen reader: several of these buttons are side by side.</summary>
        public string SubscribeLabel => _localizer.Format(IsSubscribed == true ? "collab.subscribedTo" : "collab.subscribeTo", Localizer.Isolate(Name));
        public string ErrorText => Failed ? _localizer["viewer.card.subscribeFailed"] : "";

        /// <summary>The viewer's own changes: an answer asked for before one cannot undo it.</summary>
        internal int Changes { get; set; }

        internal void Show(ChannelSubscription now)
        {
            if (now.Subscribers is { } count) Subscribers = count;
            IsSubscribed = now.IsSubscribed;
        }

        public void Open()
        {
            if (CanOpen) _list.Open(Channel.Id);
        }

        public Task ToggleAsync(CancellationToken cancellationToken = default) => _list.ToggleAsync(this, cancellationToken);
    }

    /// <summary>
    /// The channels of one video, each with its own Subscribe. Nothing subscribes to two of them at once: the button on the
    /// page only opens this list. A page makes one each time it is drawn, so another account reads the subscriptions again.
    /// </summary>
    public sealed class CreditedChannelsViewModel : ObservableObject
    {
        private readonly IViewerCardActions? _actions;
        private readonly ViewerIdentityViewModel? _identity;
        private readonly Localizer _localizer;
        private readonly Action<string>? _open;
        private readonly Func<Task> _signIn;

        /// <param name="open">Opens a channel's page; null where the app has none.</param>
        public CreditedChannelsViewModel(ChannelCredit credit, IViewerCardActions? actions, ViewerIdentityViewModel? identity, Localizer localizer, Action<string>? open, Func<Task> signIn)
        {
            Credit = credit;
            _actions = actions;
            _identity = identity;
            _localizer = localizer;
            _open = open;
            _signIn = signIn;
            Rows = credit.Channels.Select(c => new CreditedChannelRow(c, this, localizer)).ToList();
            foreach (var row in Rows)
                row.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(CreditedChannelRow.IsSubscribed)) OnPropertyChanged(nameof(FollowsAll));
                };
        }

        public ChannelCredit Credit { get; }
        public CreditText Text => Credit.Text(_localizer);
        public IReadOnlyList<CreditedChannelRow> Rows { get; }
        public bool NamesOnly => Credit.NamesOnly;
        public string Title => _localizer["collab.sheetTitle"];

        /// <summary>The page has a Subscribe button, which opens the list.</summary>
        public bool HasSubscribe => Rows.Any(r => r.CanSubscribe);

        /// <summary>The viewer follows every channel here but their own; some of them is not enough.</summary>
        public bool FollowsAll
        {
            get
            {
                var others = Rows.Where(r => r.HasChannel && !r.IsOwn).ToList();
                return others.Count > 0 && others.All(r => r.IsSubscribed == true);
            }
        }

        public string SubscribeText => _localizer[FollowsAll ? "viewer.card.subscribed" : "viewer.card.subscribe"];

        internal bool CanOpen => !NamesOnly && _open != null;
        internal void Open(string id) => _open!(id);
        internal bool Owns(string id) => !NamesOnly && _identity?.Owns(id) == true;
        internal bool CanSubscribe(string id) => !NamesOnly && _actions != null && _identity?.CanSubscribeTo(id) != false;

        /// <summary>Reads each channel's count and subscription. One without an answer stays, with what is known.</summary>
        public async Task LoadAsync(CancellationToken cancellationToken = default)
        {
            if (NamesOnly || _actions == null) return;
            await Task.WhenAll(Rows.Where(r => r.HasChannel).Select(r => LoadAsync(r, cancellationToken)));
        }

        private async Task LoadAsync(CreditedChannelRow row, CancellationToken cancellationToken)
        {
            var changes = row.Changes;
            try
            {
                var now = await _actions!.SubscriptionAsync(row.Channel.Id, cancellationToken);
                if (!cancellationToken.IsCancellationRequested && changes == row.Changes) row.Show(now);
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException || ex is OperationCanceledException)
            {
                // Subscribe asks the server itself
            }
        }

        internal async Task ToggleAsync(CreditedChannelRow row, CancellationToken cancellationToken)
        {
            if (!row.CanSubscribe || row.IsBusy) return;
            row.IsBusy = true;
            row.Failed = false;
            row.Changes++;
            var signIn = false;
            try
            {
                row.Show(await _actions!.SetSubscribedAsync(row.Channel.Id, row.IsSubscribed != true, cancellationToken));
            }
            catch (AuthRequiredException)
            {
                signIn = true;
            }
            catch (CatalogException)
            {
                row.Failed = true;
            }
            catch (OperationCanceledException)
            {
                // The page was left
            }
            finally
            {
                row.IsBusy = false;
            }

            if (signIn) await _signIn();
        }
    }
}
