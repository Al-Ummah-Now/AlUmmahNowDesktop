using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>One tall card: the title and, when there are any, the views. Text getters read the active language.</summary>
    public sealed class ShortCardViewModel
    {
        private readonly Localizer _localizer;

        public ShortCardViewModel(ViewerSearchItem item, Localizer localizer)
        {
            Item = item;
            _localizer = localizer;
        }

        public ViewerSearchItem Item { get; }
        public string Title => Item.Title.For(_localizer.Language);

        /// <summary>Empty at zero, and from a server that does not say.</summary>
        public string Views => Item.Views is > 0 ? _localizer.Views(Item.Views.Value, spellOutMillion: true) : "";

        /// <summary>What a screen reader says: the title, the views when shown, and the channel.</summary>
        public string Spoken => _localizer.JoinWrapped(Title, Views, Channel);

        private string? Channel => Item.Attribution?.For(_localizer.Language) is { Length: > 0 } name ? name : Item.Subtitle;
    }

    /// <summary>
    /// The row of Shorts on Home (wiki AUN-FEED-RANKING, 10.2): the newest ones, in the player's own order. Its answer
    /// never holds Home's videos up, and without enough Shorts there is no row.
    /// </summary>
    public sealed class HomeShortsViewModel
    {
        public const int Most = 12;
        public const int Fewest = 4;

        private readonly IViewerCollectionsClient? _client;
        private readonly Localizer _localizer;
        private readonly Navigator _navigator;
        private readonly Func<DateTimeOffset> _now;
        private int _load;
        private string? _next;
        private DateTimeOffset? _expiresAt;
        private bool _failed;

        public HomeShortsViewModel(IViewerCollectionsClient? client, Localizer localizer, Navigator navigator, Func<DateTimeOffset>? now = null)
        {
            _client = client;
            _localizer = localizer;
            _navigator = navigator;
            _now = now ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>What the viewer blocked.</summary>
        public Func<ViewerSearchItem, bool>? Hides { get; set; }

        public IReadOnlyList<ShortCardViewModel> Cards { get; private set; } = Array.Empty<ShortCardViewModel>();

        /// <summary>The first answer is on its way: cards without content keep the row's place.</summary>
        public bool IsLoading { get; private set; }

        public bool IsVisible => IsLoading || Cards.Count > 0;

        public event Action? Changed;

        /// <summary>Asks again; what is shown stays until the answer is there.</summary>
        public async Task LoadAsync(CancellationToken cancellationToken = default)
        {
            if (_client == null) return;
            var load = ++_load;
            if (Cards.Count == 0 && !IsLoading)
            {
                IsLoading = true;
                Changed?.Invoke();
            }

            ViewerSearchPage? page = null;
            try
            {
                page = await _client.ShortsAsync(null, cancellationToken);
            }
            catch (Exception e) when (e is CatalogException or AuthRequiredException or JsonException or OperationCanceledException)
            {
                // No row and no message: Home shows its videos
            }

            if (load != _load) return;
            _failed = page == null;
            if (page == null && Cards.Count > 0) return;
            var items = page?.Items.Where(item => item.Id is { Length: > 0 } && Hides?.Invoke(item) != true).Take(Most).ToArray() ?? Array.Empty<ViewerSearchItem>();
            Cards = items.Length < Fewest ? Array.Empty<ShortCardViewModel>() : items.Select(item => new ShortCardViewModel(item, _localizer)).ToArray();
            _next = page?.NextCursor;
            _expiresAt = page?.ExpiresAt;
            IsLoading = false;
            Changed?.Invoke();
        }

        /// <summary>A channel was blocked: its Shorts leave the row at once.</summary>
        public void LeaveOut()
        {
            var left = Cards.Where(card => Hides?.Invoke(card.Item) != true).ToArray();
            if (left.Length == Cards.Count) return;
            Cards = left.Length < Fewest ? Array.Empty<ShortCardViewModel>() : left;
            Changed?.Invoke();
        }

        /// <summary>Back on Home, or Home is drawn again: asks after a failure, or when the pictures' addresses have ended.</summary>
        public Task RefreshIfStaleAsync() =>
            _refresh is { IsCompleted: false } ? _refresh
            : !IsLoading && (_failed || _expiresAt <= _now()) ? _refresh = LoadAsync() : Task.CompletedTask;

        private Task? _refresh;

        /// <summary>
        /// How many places the card at <paramref name="first"/> moved when the row was read again, so that the row can stay
        /// at it; 0 when it is gone.
        /// </summary>
        public static int Moved(IReadOnlyList<ShortCardViewModel> before, IReadOnlyList<ShortCardViewModel> now, int first)
        {
            if (first < 0 || first >= before.Count) return 0;
            for (var i = 0; i < now.Count; i++)
                if (now[i].Item.Id == before[first].Item.Id) return i - first;
            return 0;
        }

        /// <summary>
        /// The space between two pictures: the design's, and a little less or more in a row that would end with a whole
        /// card, so that the next one always peeks in.
        /// </summary>
        public static int Gap(double row, int picture, int gap = 18, int least = 12, int peek = 24)
        {
            var whole = Math.Floor(row / (picture + gap));
            var shown = row - whole * (picture + gap);
            if (whole < 1) return gap;
            if (shown < peek) return Math.Max(least, (int)Math.Floor(gap - (peek - shown) / whole));
            var most = picture - peek / 2;
            return shown > most ? (int)Math.Ceiling(gap + (shown - most) / whole) : gap;
        }

        /// <summary>The tall player at this card; it goes on in the row's order, and then with the Shorts after them.</summary>
        public void Open(ShortCardViewModel card)
        {
            var items = Cards.Select(c => c.Item).ToArray();
            var index = Array.IndexOf(items, card.Item);
            if (index < 0) return;
            _navigator.Push(new Route.PlaybackQueue(_localizer.Text("viewer.nav.shorts"), items, index, shorts: true, cursor: _next));
        }

        public void SeeAll() => _navigator.Push(new Route.Shorts());
    }
}
