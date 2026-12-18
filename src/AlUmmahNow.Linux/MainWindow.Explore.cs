using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private Gtk.Widget BuildExplore(Route.Explore route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var vm = new ViewerExploreViewModel(_search!, _navigator, _localizer, route.Language, token);
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(24);
        page.SetMarginBottom(24);
        page.Append(ExploreHeading(_localizer["viewer.explore"], "title-1"));

        var languages = Gtk.DropDown.NewFromStrings(ViewerExploreViewModel.Languages.Select(vm.LanguageLabel).ToArray());
        languages.SetSelected((uint)Array.IndexOf(ViewerExploreViewModel.Languages, route.Language));
        languages.SetHalign(Gtk.Align.Start);
        languages.SetTooltipText(_localizer["viewer.explore.language"]);
        languages.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected" && languages.GetSelected() < ViewerExploreViewModel.Languages.Length)
                _navigator.Push(new Route.Explore(ViewerExploreViewModel.Languages[languages.GetSelected()]));
        };
        page.Append(languages);

        var seasonal = ExploreSlot(page);
        var trending = ExploreSlot(page);
        var categories = ExploreSlot(page);
        if (LiveList.OnAir.Count > 0)
        {
            var live = ExploreSlot(page);
            live.Append(ExploreHeading(_localizer["viewer.explore.live"]));
            foreach (var card in LiveList.OnAir.Take(8))
                live.Append(SearchButton(_localizer.Join(card.Title, card.Channel, card.Stats), () => LiveList.Open(card)));
        }
        var channels = ExploreSlot(page);

        Task LoadExplore()
        {
            ClearSearchBox(seasonal);
            ClearSearchBox(categories);
            ClearSearchBox(channels);
            categories.Append(ExploreHeading(_localizer["viewer.explore.loading"]));
            return vm.LoadExploreAsync(data =>
            {
                ClearSearchBox(categories);
                if (data == null)
                {
                    ExploreError(categories, LoadExplore);
                    return;
                }
                foreach (var rail in data.Seasonal)
                    FillExploreItems(seasonal, rail.Title.For(_localizer.Language), rail.Items);
                if (data.Categories.Count > 0)
                {
                    categories.Append(ExploreHeading(_localizer["viewer.explore.categories"]));
                    foreach (var item in data.Categories)
                        categories.Append(SearchButton(vm.CategoryLabel(item), () => vm.Browse(item)));
                }
                FillExploreItems(channels, _localizer["viewer.explore.channels"], data.NewChannels);
            });
        }

        Task LoadTrending()
        {
            ClearSearchBox(trending);
            trending.Append(ExploreHeading(_localizer["viewer.explore.loading"]));
            return vm.LoadTrendingAsync(data =>
            {
                ClearSearchBox(trending);
                if (data == null) ExploreError(trending, LoadTrending);
                else FillExploreItems(trending, vm.TrendingLabel(data), data.Videos);
            });
        }

        _page.After(() => _ = Task.WhenAll(LoadExplore(), LoadTrending()));
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetChild(page);
        return scroll;
    }

    private static Gtk.Box ExploreSlot(Gtk.Box page)
    {
        var slot = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        page.Append(slot);
        return slot;
    }

    private static Gtk.Label ExploreHeading(string text, string style = "title-3")
    {
        var label = Gtk.Label.New(text);
        label.SetHalign(Gtk.Align.Start);
        label.SetWrap(true);
        label.AddCssClass(style);
        return label;
    }

    private void ExploreError(Gtk.Box slot, Func<Task> retry)
    {
        slot.Append(ExploreHeading(_localizer["viewer.explore.error"]));
        slot.Append(SearchButton(_localizer["viewer.search.retry"], () => _ = retry()));
    }

    private void FillExploreItems(Gtk.Box slot, string label, IReadOnlyList<ViewerSearchItem> items)
    {
        if (items.Count == 0) return;
        slot.Append(ExploreHeading(label));
        foreach (var item in items) slot.Append(SearchButton(_search!.Display(item), () => _search.Open(item)));
    }
}
