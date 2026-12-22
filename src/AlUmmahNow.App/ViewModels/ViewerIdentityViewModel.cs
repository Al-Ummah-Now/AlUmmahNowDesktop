using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// Act as in the viewer: the account menu lists the person (name + "Personal") and the channels they
    /// own or help run (name + "Channel", with the role when not the owner). The choice is made only in
    /// that menu (owner rule); comments, likes and subscriptions then go out as that identity through
    /// the channelId header, the website's contract. Action UIs show only the acting avatar.
    /// The choice is kept per account, and falls back to the person when the channel is no longer listed.
    /// </summary>
    public sealed class ViewerIdentityViewModel : IViewerActingIdentity
    {
        private readonly AuthViewModel _auth;
        private readonly AppSettings _settings;
        private readonly SettingsStore _store;
        private readonly Localizer _localizer;
        private int _generation;
        private string? _subject;

        public ViewerIdentityViewModel(AuthViewModel auth, AppSettings settings, SettingsStore store, Localizer localizer)
        {
            _auth = auth;
            _settings = settings;
            _store = store;
            _localizer = localizer;
            _auth.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AuthViewModel.IsSignedIn)) _ = RefreshAsync();
            };
        }

        /// <summary>Set once the viewer's API client exists (it also reads <see cref="ChannelId"/>).</summary>
        public IViewerIdentityClient? Client { get; set; }

        /// <summary>Raised on the UI thread when the list or the acting identity changes.</summary>
        public event EventHandler? Changed;

        public IReadOnlyList<StudioChannel> Channels { get; private set; } = Array.Empty<StudioChannel>();

        public ViewerPerson? Person { get; private set; }

        /// <summary>The acting channel, or null when acting as the person.</summary>
        public StudioChannel? ActiveChannel { get; private set; }

        /// <inheritdoc/>
        public string? ChannelId => _auth.IsSignedIn && _auth.Subject == _subject ? ActiveChannel?.Id : null;

        /// <summary>The person's label: profile name, else email, else id. Never an @handle.</summary>
        public string PersonName => AccountName.Label(Person?.Name, _auth.AccountName, _auth.Subject ?? "");

        /// <summary>The person row, then the channel rows, names in the interface language.</summary>
        public IReadOnlyList<IdentityRow> Rows
        {
            get
            {
                if (!_auth.IsSignedIn || _auth.Subject is not { } subject) return Array.Empty<IdentityRow>();
                var person = IdentityMenu.Person(subject, PersonName, Person?.AvatarUrl, ActiveChannel == null, Text, _localizer.Separator);
                var shown = Channels.Select(Localized).ToList();
                var active = ActiveChannel == null ? null : shown.FirstOrDefault(c => c.Id == ActiveChannel.Id);
                return new[] { person }.Concat(IdentityMenu.Channels(shown, active, Text, _localizer.Separator)).ToList();
            }
        }

        /// <summary>The other people signed in on this device: picking one switches to them.</summary>
        public IReadOnlyList<IdentityRow> OtherAccounts =>
            IdentityMenu.Accounts(_auth.Accounts.Where(a => a.UserId != _auth.Subject).ToList(), null, a => AccountName.Label(a.DisplayName, a.Email, a.UserId), Text, _localizer.Separator);

        /// <summary>"Sign out", with the name when others stay signed in.</summary>
        public string SignOutText => OtherAccounts.Count == 0 ? _localizer["auth.signOut"] : _localizer.Format("studio.shell.signOutOf", Localizer.Isolate(PersonName));

        /// <summary>The row the account button and every action avatar show; null when signed out.</summary>
        public IdentityRow? Current => Rows.FirstOrDefault(r => r.IsActive);

        /// <summary>Accessible name of the acting avatar: "Acting as {name}".</summary>
        public string CurrentName => Current is { } row ? _localizer.Format(ActingAs.ButtonNameKey, row.Name) : "";

        /// <summary>Acts as the row's channel, or as the person for the person row.</summary>
        public void Choose(IdentityRow row)
        {
            if (_auth.Subject is not { } subject) return;
            var channel = row.Kind == IdentityKind.Channel ? Channels.FirstOrDefault(c => c.Id == row.Id) : null;
            if (row.Kind == IdentityKind.Channel && channel == null) return;
            ActiveChannel = channel;
            var saved = _settings.ActingChannels ??= new Dictionary<string, string>();
            if (channel == null) saved.Remove(subject);
            else saved[subject] = channel.Id;
            _store.Save(_settings);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Reads the person and their channels; call at start and after the account changes.</summary>
        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            var generation = Interlocked.Increment(ref _generation);
            var subject = _auth.IsSignedIn ? _auth.Subject : null;
            if (subject != _subject && _subject != null)
            {
                // Never one account's name or channel with another's token, not even while the new ones load
                Person = null;
                Channels = Array.Empty<StudioChannel>();
                ActiveChannel = null;
                Changed?.Invoke(this, EventArgs.Empty);
            }

            _subject = subject;
            if (subject == null || Client is not { } client)
            {
                Person = null;
                Channels = Array.Empty<StudioChannel>();
                ActiveChannel = null;
                Changed?.Invoke(this, EventArgs.Empty);
                return;
            }

            ViewerPerson? person = null;
            IReadOnlyList<StudioChannel> channels = Array.Empty<StudioChannel>();
            try
            {
                var me = client.MeAsync(_localizer.Language, cancellationToken);
                var mine = client.MyChannelsAsync(cancellationToken);
                person = await me;
                channels = (await mine).Where(c => !c.IsSuspended).ToList();
            }
            catch (Exception ex) when (ex is CatalogException || ex is AuthRequiredException)
            {
                // The person can still act as themselves; the channels show again on the next refresh
            }

            // Another account (or a sign-out) came meanwhile: this answer is stale
            if (generation != _generation || _auth.Subject != subject) return;
            Person = person;
            Channels = channels;
            var savedId = _settings.ActingChannels != null && _settings.ActingChannels.TryGetValue(subject, out var id) ? id : null;
            ActiveChannel = savedId == null ? null : channels.FirstOrDefault(c => c.Id == savedId);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private string Text(string key) => _localizer[key];

        private StudioChannel Localized(StudioChannel c) =>
            c.NameLocalized.TryGetValue(_localizer.Language, out var name) && !string.IsNullOrWhiteSpace(name)
                ? new StudioChannel(c.Id, name, c.Handle, c.AvatarUrl, c.IsMain, c.Role, c.Capabilities, c.IsSuspended, c.NameLocalized)
                : c;
    }
}
