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
        var languages = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var language in ViewerExploreViewModel.Languages)
        {
            var choice = SearchButton(vm.LanguageLabel(language), () => _navigator.Push(new Route.Explore(language)));
            if (language == route.Language) choice.Style = ViewerTheme.AccentButton;
            languages.Children.Add(choice);
        }
        page.Children.Add(languages);

        var seasonal = ExploreSlot(page);
        var trending = ExploreSlot(page);
        var categories = ExploreSlot(page);
        if (LiveList.OnAir.Count > 0)
        {
            var live = ExploreSlot(page);
            live.Children.Add(ExploreHeading(_localizer["viewer.explore.live"]));
            AddViewerGrid(live, LiveList.OnAir.Take(8).Select(card => (FrameworkElement)SearchItemButton(
                new ViewerSearchItem("live", card.Id, new LocalizedText(card.Title), _localizer.Join(card.Channel, card.Stats),
                    ThumbnailUrl: card.ThumbnailUrl), () => LiveList.Open(card))));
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
                    AddViewerGrid(categories, data.Categories.Select(item => (FrameworkElement)SearchItemButton(
                        new ViewerSearchItem("category", item.Value, new LocalizedText(vm.CategoryLabel(item)), null,
                            ThumbnailUrl: item.ArtworkUrl), () => vm.Browse(item))));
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
        AddViewerGrid(slot, items.Select(item => (FrameworkElement)SearchItemButton(item)));
    }
}
