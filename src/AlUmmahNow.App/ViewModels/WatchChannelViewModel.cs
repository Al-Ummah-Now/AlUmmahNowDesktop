using System;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.CoreBridge;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// The watch page's channel row, as on the website (VideoDetails.tsx, WatchSubscribe.tsx): the logo or the name's first
    /// letter, the name over its subscriber count, both opening the channel, and Subscribe. A video without a channel id (an
    /// old import) has no channel to open or subscribe to: the logo and the name only. A page makes one each time it is
    /// drawn, so another account or acting channel reads the subscription again.
    /// </summary>
    public sealed partial class WatchChannelViewModel : ObservableObject
    {
        private readonly Video _video;
        private readonly ViewerIdentityViewModel? _identity;
        private readonly IViewerCardActions? _actions;
        private readonly Localizer _localizer;
        private readonly Action<string>? _open;
        private readonly Func<Task> _signIn;

        [ObservableProperty] private bool _isSubscribed;
        [ObservableProperty] private long? _subscribers;
        /// <summary>The subscription is being read or changed: Subscribe waits.</summary>
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private bool _failed;

        /// <param name="identity">The viewer's channel access. The video owner field identifies the uploader.</param>
        /// <param name="open">Opens a channel's page; null where the app has none.</param>
        public WatchChannelViewModel(Video video, IViewerCardActions? actions, ViewerIdentityViewModel? identity, Localizer localizer, Action<string>? open, Func<Task> signIn)
        {
            _video = video;
            _identity = identity;
            _actions = actions;
            _localizer = localizer;
            _open = open;
            _signIn = signIn;
            HasChannel = !string.IsNullOrEmpty(video.ChannelId);
        }

        public string Name => _video.ChannelName.For(_localizer.Language);
        public string Letter => Initials.FirstLetter(Name);
        public string? AvatarUrl => _video.ChannelAvatarUrl;
        public bool HasChannel { get; }
        public bool CanOpen => HasChannel && _open != null;
        public bool CanSubscribe => HasChannel && _actions != null && _identity?.CanSubscribeTo(_video.ChannelId!) != false;

        /// <summary>"1.2K subscribers"; empty until it is known.</summary>
        public string SubscribersText => Subscribers is { } count ? _localizer.CountNoun(count, "viewer.card.subscribers") : "";
        public string SubscribeText => _localizer[IsSubscribed ? "viewer.card.subscribed" : "viewer.card.subscribe"];
        public string ErrorText => Failed ? _localizer["viewer.card.subscribeFailed"] : "";

        public void Open()
        {
            if (CanOpen) _open!(_video.ChannelId!);
        }

        /// <summary>Reads the count and whether the viewer is subscribed. Without an answer the row stays, with no count.</summary>
        public async Task LoadAsync(CancellationToken cancellationToken = default)
        {
            if (!HasChannel || _actions == null || IsBusy) return;
            IsBusy = true;
            try
            {
                var now = await _actions.SubscriptionAsync(_video.ChannelId!, cancellationToken);
                if (!cancellationToken.IsCancellationRequested) Show(now);
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException || ex is OperationCanceledException)
            {
                // The count is extra: the video plays, and Subscribe asks the server itself
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>Subscribes or unsubscribes, whichever the button says; signs in first when nobody is.</summary>
        public async Task ToggleAsync(CancellationToken cancellationToken = default)
        {
            if (!CanSubscribe || IsBusy) return;
            IsBusy = true;
            Failed = false;
            var signIn = false;
            try
            {
                Show(await _actions!.SetSubscribedAsync(_video.ChannelId!, !IsSubscribed, cancellationToken));
            }
            catch (AuthRequiredException)
            {
                signIn = true;
            }
            catch (CatalogException)
            {
                Failed = true;
            }
            catch (OperationCanceledException)
            {
                // The page was left
            }
            finally
            {
                IsBusy = false;
            }

            if (signIn) await _signIn();
        }

        private void Show(ChannelSubscription now)
        {
            IsSubscribed = now.IsSubscribed;
            if (now.Subscribers is { } count) Subscribers = count;
        }
    }
}
