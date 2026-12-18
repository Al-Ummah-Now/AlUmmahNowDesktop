using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    private FrameworkElement BuildExplore(Route.Explore route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var vm = new ViewerExploreViewModel(_search!, _navigator, _localizer, route.Language, token);
        var page = new StackPanel { Padding = new Thickness(24), Spacing = 16 };
        page.Children.Add(ExploreHeading(_localizer["viewer.explore"], 26));
        var languages = new ComboBox { Header = _localizer["viewer.explore.language"] };
        foreach (var language in ViewerExploreViewModel.Languages) languages.Items.Add(vm.LanguageLabel(language));
        languages.SelectedIndex = Array.IndexOf(ViewerExploreViewModel.Languages, route.Language);
        languages.SelectionChanged += (_, _) =>
        {
            if (languages.SelectedIndex >= 0)
                _navigator.Push(new Route.Explore(ViewerExploreViewModel.Languages[languages.SelectedIndex]));
        };
        page.Children.Add(languages);

        var seasonal = ExploreSlot(page);
        var trending = ExploreSlot(page);
        var categories = ExploreSlot(page);
        if (LiveList.OnAir.Count > 0)
        {
            var live = ExploreSlot(page);
            live.Children.Add(ExploreHeading(_localizer["viewer.explore.live"]));
            foreach (var card in LiveList.OnAir.Take(8))
                live.Children.Add(SearchButton(_localizer.Join(card.Title, card.Channel, card.Stats), () => LiveList.Open(card)));
        }
        var channels = ExploreSlot(page);

        Task LoadExplore()
        {
            seasonal.Children.Clear();
            categories.Children.Clear();
            channels.Children.Clear();
            categories.Children.Add(ExploreHeading(_localizer["viewer.explore.loading"]));
            return vm.LoadExploreAsync(data =>
            {
                categories.Children.Clear();
                if (data == null)
                {
                    ExploreError(categories, LoadExplore);
                    return;
                }
                foreach (var rail in data.Seasonal)
                    FillExploreItems(seasonal, rail.Title.For(_localizer.Language), rail.Items);
                if (data.Categories.Count > 0)
                {
                    categories.Children.Add(ExploreHeading(_localizer["viewer.explore.categories"]));
                    foreach (var item in data.Categories)
                        categories.Children.Add(SearchButton(vm.CategoryLabel(item), () => vm.Browse(item)));
                }
                FillExploreItems(channels, _localizer["viewer.explore.channels"], data.NewChannels);
            });
        }

        Task LoadTrending()
        {
            trending.Children.Clear();
            trending.Children.Add(ExploreHeading(_localizer["viewer.explore.loading"]));
            return vm.LoadTrendingAsync(data =>
            {
                trending.Children.Clear();
                if (data == null) ExploreError(trending, LoadTrending);
                else FillExploreItems(trending, vm.TrendingLabel(data), data.Videos);
            });
        }

        _page.After(() => CrashLog.Observe(Task.WhenAll(LoadExplore(), LoadTrending()), "load viewer explore"));
        return new ScrollViewer
        {
            Content = page,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
    }

    private static StackPanel ExploreSlot(StackPanel page)
    {
        var slot = new StackPanel { Spacing = 6 };
        page.Children.Add(slot);
        return slot;
    }

    private static TextBlock ExploreHeading(string text, int size = 20) =>
        new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };

    private void ExploreError(StackPanel slot, Func<Task> retry)
    {
        slot.Children.Add(ExploreHeading(_localizer["viewer.explore.error"]));
        slot.Children.Add(SearchButton(_localizer["viewer.search.retry"], () => CrashLog.Observe(retry(), "retry viewer explore")));
    }

    private void FillExploreItems(StackPanel slot, string label, IReadOnlyList<ViewerSearchItem> items)
    {
        if (items.Count == 0) return;
        slot.Children.Add(ExploreHeading(label));
        foreach (var item in items) slot.Children.Add(SearchButton(_search!.Display(item), () => _search.Open(item)));
    }
}
