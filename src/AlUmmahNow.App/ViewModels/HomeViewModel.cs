using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AlUmmahNow.App.ViewModels
{
    public enum LoadState { Loading, Content, Empty, Error }

    public sealed class RailViewModel
    {
        private readonly Localizer _localizer;

        public RailViewModel(string titleKey, IReadOnlyList<VideoCardViewModel> items, Localizer localizer,
            DiscoveryHomeRail? discovery = null)
        {
            TitleKey = titleKey;
            Discovery = discovery;
            Items = items;
            _localizer = localizer;
        }

        public string TitleKey { get; }
        public DiscoveryHomeRail? Discovery { get; }
        public string Title => Discovery?.Label == "top"
            ? _localizer.Format(TitleKey, Discovery.CategoryLabel.For(_localizer.Language)) : _localizer[TitleKey];
        public IReadOnlyList<VideoCardViewModel> Items { get; }
    }

    public sealed partial class HomeViewModel : ObservableObject
    {
        // The categories are only for the TV, which has no ranked Home. Elsewhere the server says which rows there are,
        // and an admin can hide the categories: they must not come back when Home cannot be read.
        private static readonly (string Key, VideoSort Sort, string? Category)[] RailDefinitions =
        {
            ("home.rail.latest", VideoSort.Date, null),
            ("home.rail.popular", VideoSort.Views, null),
            ("home.rail.quran", VideoSort.Date, "quran_recitation"),
            ("home.rail.tafsir", VideoSort.Date, "quran_tafsir"),
            ("home.rail.hadith", VideoSort.Date, "hadith_studies"),
            ("home.rail.fiqh", VideoSort.Date, "fiqh"),
            ("home.rail.history", VideoSort.Date, "islamic_history"),
            ("home.rail.nasheed", VideoSort.Date, "islamic_nasheed"),
            ("home.rail.ramadan", VideoSort.Date, "ramadan"),
        };

        private const int RailSize = 20;
        private const int MaxRailPages = 3;

        private readonly ICatalogClient _catalog;
        private readonly Localizer _localizer;
        private readonly Navigator _navigator;
        private readonly IDiscoveryHomeClient? _discovery;
        private readonly Func<CancellationToken, Task<bool>>? _categoriesHidden;
        private readonly string? _format;
        private int _loadVersion;

        [ObservableProperty]
        private LoadState _state = LoadState.Loading;

        [ObservableProperty]
        private VideoCardViewModel? _featured;

        public HomeViewModel(ICatalogClient catalog, Localizer localizer, Navigator navigator, IDiscoveryHomeClient? discovery = null,
            IViewerCollectionsClient? shorts = null, Func<CancellationToken, Task<bool>>? categoriesHidden = null)
        {
            _catalog = catalog;
            _localizer = localizer;
            _navigator = navigator;
            _discovery = discovery;
            _categoriesHidden = categoriesHidden;
            // Shorts leave the other lists only where they have their own row
            _format = shorts != null ? "video" : null;
            Shorts = new HomeShortsViewModel(shorts, localizer, navigator);
        }

        /// <summary>The row of Shorts, after the first row of videos.</summary>
        public HomeShortsViewModel Shorts { get; }

        /// <summary>What the viewer blocked: it is not shown, also from an answer that was on its way.</summary>
        public ViewerBlocksViewModel? Blocks
        {
            get => _blocks;
            set
            {
                _blocks = value;
                Shorts.Hides = value == null ? null : value.Hides;
            }
        }

        private ViewerBlocksViewModel? _blocks;

        public bool HasRankedRails { get; private set; }

        public ObservableCollection<RailViewModel> Rails { get; } = new();

        [RelayCommand]
        public async Task LoadAsync(CancellationToken cancellationToken = default)
        {
            var load = ++_loadVersion;
            State = LoadState.Loading;
            HasRankedRails = false;
            Rails.Clear();
            Featured = null;
            // Not waited for: it comes to Home when it is there
            _ = Shorts.LoadAsync(cancellationToken);

            if (_discovery != null)
            {
                try
                {
                    var latestTask = LoadRailAsync("home.rail.latest", VideoSort.Date, null, cancellationToken);
                    var discoveryTask = _discovery.HomeRailsAsync(_localizer.Language, cancellationToken);
                    await Task.WhenAll(latestTask, discoveryTask);
                    var latest = Without(await latestTask);
                    var ranked = await discoveryTask;
                    if (load != _loadVersion || cancellationToken.IsCancellationRequested) return;
                    if (ranked.Count > 0)
                    {
                        foreach (var rail in ranked)
                        {
                            var titleKey = "home.rank." + rail.Label;
                            if (rail.Label == "top" && string.IsNullOrWhiteSpace(rail.CategoryLabel.For(_localizer.Language)))
                                continue;
                            if (_localizer[titleKey] == titleKey) continue;
                            if (Without(new RailViewModel(titleKey, rail.Videos.Select(ToCard).ToArray(), _localizer, rail)) is { } shown) Rails.Add(shown);
                        }

                        if (Rails.Count > 0)
                        {
                            var candidates = latest?.Items ?? Array.Empty<VideoCardViewModel>();
                            Featured = candidates.FirstOrDefault(card => card.Video.IsFeatured)
                                ?? candidates.FirstOrDefault(card => !card.Video.IsUpright)
                                ?? candidates.FirstOrDefault();
                            if (latest is { Items.Count: > 0 }) Rails.Add(latest);
                            HasRankedRails = true;
                            State = LoadState.Content;
                            return;
                        }
                    }
                }
                catch (CatalogException) { }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            }
            if (load != _loadVersion || cancellationToken.IsCancellationRequested) return;

            List<Task<RailViewModel?>> Read(bool categories) =>
                RailDefinitions.Where(d => d.Category != null == categories).Select(d => LoadRailAsync(d.Key, d.Sort, d.Category, cancellationToken)).ToList();
            var tasks = Read(categories: false);
            if (_discovery == null && (_categoriesHidden == null || !await _categoriesHidden(cancellationToken))) tasks.AddRange(Read(categories: true));
            var rails = await Task.WhenAll(tasks);
            if (load != _loadVersion || cancellationToken.IsCancellationRequested) return;

            foreach (var rail in rails)
            {
                if (Without(rail) is { Items.Count: > 0 } shown) Rails.Add(shown);
            }

            Featured = Rails.FirstOrDefault()?.Items.FirstOrDefault();
            // A rail that fails alone is hidden; only a total failure is an error.
            State = rails.All(r => r == null) ? LoadState.Error
                : Rails.Count == 0 ? LoadState.Empty
                : LoadState.Content;
        }

        /// <summary>A channel was blocked: what is shown stays, without its videos.</summary>
        public void LeaveOut()
        {
            if (Blocks is not { } blocks) return;
            Shorts.LeaveOut();
            for (var i = Rails.Count - 1; i >= 0; i--)
            {
                var left = Without(Rails[i]);
                if (left == null) Rails.RemoveAt(i);
                else if (!ReferenceEquals(left, Rails[i])) Rails[i] = left;
            }

            if (Featured is { } featured && blocks.Hides(featured.Video)) Featured = Rails.FirstOrDefault()?.Items.FirstOrDefault();
            if (State == LoadState.Content && Rails.Count == 0) State = LoadState.Empty;
        }

        /// <summary>The row without what the viewer blocked; null when nothing is left of it.</summary>
        private RailViewModel? Without(RailViewModel? rail)
        {
            if (rail == null || Blocks is not { } blocks) return rail;
            var left = rail.Items.Where(card => !blocks.Hides(card.Video)).ToArray();
            return left.Length == rail.Items.Count ? rail : left.Length == 0 ? null : new RailViewModel(rail.TitleKey, left, _localizer, rail.Discovery);
        }

        private VideoCardViewModel ToCard(Video video) => new VideoCardViewModel(video, _localizer);

        public void Open(VideoCardViewModel card) => _navigator.Push(new Route.Watch(card.Id));

        private async Task<RailViewModel?> LoadRailAsync(string key, VideoSort sort, string? category, CancellationToken cancellationToken)
        {
            try
            {
                // The list endpoint filters after paging, so a page can be short while more remain.
                var cards = new List<VideoCardViewModel>();
                string? cursor = null;
                for (var page = 0; page < MaxRailPages && cards.Count < RailSize; page++)
                {
                    var result = await _catalog.ListVideosAsync(new VideoQuery { Limit = 50, Sort = sort, Category = category, Cursor = cursor, Format = _format }, cancellationToken);
                    cards.AddRange(result.Items.Where(v => v.IsPlayable).Select(v => new VideoCardViewModel(v, _localizer)));
                    cursor = result.Cursor;
                    if (string.IsNullOrEmpty(cursor)) break;
                }

                if (cards.Count > RailSize) cards.RemoveRange(RailSize, cards.Count - RailSize);
                return new RailViewModel(key, cards, _localizer);
            }
            catch (CatalogException)
            {
                return null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }
    }
}
