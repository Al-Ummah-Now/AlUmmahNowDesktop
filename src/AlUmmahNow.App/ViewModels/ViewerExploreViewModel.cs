using System;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    public sealed class ViewerExploreViewModel
    {
        public static string CategoryIcon(string? category) => category switch
        {
            "quran_recitation" or "quran_tafsir" => "📖",
            "hadith_studies" => "📜",
            "islamic_history" => "🏛",
            "fiqh" => "⚖",
            "islamic_nasheed" => "♫",
            "ramadan" => "☾",
            "khutbah" => "◉",
            _ => "✦",
        };

        public static readonly string?[] Languages = { null, "ar", "en" };
        private readonly ViewerSearchViewModel _search;
        private readonly Navigator _navigator;
        private readonly Localizer _localizer;
        private readonly string? _language;
        private readonly CancellationToken _token;

        public ViewerExploreViewModel(ViewerSearchViewModel search, Navigator navigator, Localizer localizer,
            string? language, CancellationToken token)
        {
            _search = search;
            _navigator = navigator;
            _localizer = localizer;
            _language = language;
            _token = token;
        }

        public Task LoadExploreAsync(Action<ViewerExplorePage?> deliver) =>
            LoadAsync(() => _search.Explore!.ExploreAsync(_language, _token), deliver);

        public Task LoadTrendingAsync(Action<ExploreTrending?> deliver) =>
            LoadAsync(() => _search.Explore!.TrendingAsync(_language, _token), deliver);

        private async Task LoadAsync<T>(Func<Task<T>> load, Action<T?> deliver) where T : class
        {
            T? result = null;
            try { result = await load(); }
            catch (CatalogException) { }
            catch (OperationCanceledException) { }
            if (!_token.IsCancellationRequested) deliver(result);
        }

        public string CategoryLabel(ExploreCategory item) =>
            _localizer.Join(item.Title.For(_localizer.Language), _localizer.Compact(item.Count, spellOutMillion: true));

        public void Browse(ExploreCategory item) => _navigator.Push(new Route.Search(
            new ViewerSearchQuery("", "video", Category: item.Value, Language: _language)));

        public string TrendingLabel(ExploreTrending rail) => _localizer[rail.Label switch
        {
            "new_this_week" => "viewer.explore.new",
            "popular_this_month" => "viewer.explore.popular",
            _ => "viewer.explore.trending"
        }];

        public string LanguageLabel(string? language) => _localizer["viewer.explore.language." + (language ?? "all")];
    }
}
