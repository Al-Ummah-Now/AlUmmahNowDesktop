using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private readonly ViewerSearchViewModel? _search;
    private CancellationTokenSource? _searchView;
    private CancellationTokenSource? _suggestionRequest;
    private Gtk.Box? _searchSuggestions;

    private void ResetSearchView()
    {
        _suggestionRequest?.Cancel();
        _searchView?.Cancel();
        _searchView?.Dispose();
        _searchView = null;
        _searchSuggestions = null;
    }

    private Gtk.Widget BuildSearchBox()
    {
        var suggestions = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        suggestions.SetVisible(false);
        suggestions.SetMarginStart(24);
        suggestions.SetMarginEnd(24);
        _searchSuggestions = suggestions;

        var entry = Gtk.Entry.New();
        entry.SetPlaceholderText(_localizer["viewer.search"]);
        entry.SetTooltipText(_localizer["viewer.search"]);
        entry.SetMaxLength(200);
        entry.SetText((_navigator.Current as Route.Search)?.Query.Text ?? "");
        entry.OnActivate += (_, _) => _search!.Submit(entry.GetText());
        entry.OnChanged += (_, _) => _ = UpdateSuggestionsAsync(entry, suggestions);

        var controls = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        controls.Append(entry);
        controls.Append(SearchButton(_localizer["viewer.search"], () => _search!.Submit(entry.GetText())));
        controls.Append(SearchButton(_localizer["viewer.search.suggestions"], () =>
        {
            if (suggestions.GetVisible())
            {
                _suggestionRequest?.Cancel();
                suggestions.SetVisible(false);
            }
            else _ = UpdateSuggestionsAsync(entry, suggestions);
        }));
        return controls;
    }

    private async Task UpdateSuggestionsAsync(Gtk.Entry entry, Gtk.Box suggestions)
    {
        _suggestionRequest?.Cancel();
        using var request = _suggestionRequest = new CancellationTokenSource();
        try
        {
            var items = await _search!.SuggestAsync(entry.GetText(), request.Token);
            if (request.IsCancellationRequested) return;
            ClearSearchBox(suggestions);
            foreach (var item in items)
                suggestions.Append(SearchButton(_search.Display(item), () =>
                {
                    suggestions.SetVisible(false);
                    _search.Open(item);
                }));
            if (string.IsNullOrWhiteSpace(entry.GetText()) && items.Count > 0)
                suggestions.Append(SearchButton(_localizer["viewer.search.clear"], () =>
                {
                    _search.ClearRecent();
                    suggestions.SetVisible(false);
                }));
            suggestions.SetVisible(items.Count > 0);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_suggestionRequest, request)) _suggestionRequest = null;
        }
    }

    private Gtk.Widget BuildSearchResults(Route.Search route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var state = new ViewerSearchResults(_search!, route.Query, token);
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(24);
        page.SetMarginBottom(24);
        var title = Gtk.Label.New(string.IsNullOrEmpty(route.Query.Text) ? _localizer["viewer.search.results"]
            : _localizer.Format("viewer.search.heading", Localizer.Isolate(route.Query.Text)));
        title.AddCssClass("title-1");
        title.SetWrap(true);
        title.SetHalign(Gtk.Align.Start);
        page.Append(title);

        var filters = ViewerSearchResults.Filters;
        var filter = Gtk.DropDown.NewFromStrings(filters.Select(item => _localizer["viewer.search.kind." + item.Label]).ToArray());
        var selected = Array.FindIndex(filters, item => item.Type == route.Query.Type && item.Format == route.Query.Format);
        filter.SetSelected((uint)Math.Max(0, selected));
        filter.SetHalign(Gtk.Align.Start);
        filter.SetTooltipText(_localizer["viewer.search.type"]);
        filter.OnNotify += (_, args) =>
        {
            if (filter.GetSelected() >= filters.Length) return;
            var item = filters[filter.GetSelected()];
            if (item.Type != route.Query.Type || item.Format != route.Query.Format)
                _navigator.Replace(new Route.Search(route.Query with { Type = item.Type, Format = item.Format,
                    Duration = item.Type == "video" ? route.Query.Duration : null }));
        };
        page.Append(filter);
        var advanced = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        foreach (var definition in ViewerSearchFilters.All)
        {
            if (definition.Key == "duration" && route.Query.Type is not (null or "video")) continue;
            var option = Gtk.DropDown.NewFromStrings(definition.Options.Select(value =>
                _localizer["viewer.search.filter." + definition.Key + "." + value]).ToArray());
            option.SetSelected((uint)Math.Max(0, Array.IndexOf(definition.Options, definition.Selected(route.Query))));
            option.SetHalign(Gtk.Align.Start);
            advanced.Append(ExploreHeading(_localizer["viewer.search.filter." + definition.Key], "heading"));
            advanced.Append(option);
            option.OnNotify += (_, args) =>
            {
                if (args.Pspec.GetName() == "selected" && option.GetSelected() < definition.Options.Length)
                    _navigator.Replace(new Route.Search(definition.Apply(route.Query, definition.Options[option.GetSelected()])));
            };
        }
        var expand = Gtk.ToggleButton.NewWithLabel(_localizer["viewer.search.filters"]);
        expand.SetHalign(Gtk.Align.Start);
        expand.SetActive(route.Query.Sort != null || route.Query.Date != null || route.Query.Language != null
            || route.Query.Duration != null || route.Query.Verified);
        advanced.SetVisible(expand.GetActive());
        expand.OnToggled += (_, _) => advanced.SetVisible(expand.GetActive());
        page.Append(expand);
        page.Append(advanced);

        var results = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        page.Append(results);
        state.Changed += () =>
        {
            ClearSearchBox(results);
            foreach (var item in state.Items)
                results.Append(SearchItemButton(item));
            if (state.Loading || state.Failed || state.Items.Count == 0)
                results.Append(Gtk.Label.New(_localizer[state.Loading ? "viewer.search.loading" :
                    state.Failed ? "viewer.search.error" : "viewer.search.empty"]));
            if (state.Failed || state.HasMore && !state.Loading)
                results.Append(SearchButton(_localizer[state.Failed ? "viewer.search.retry" : "viewer.search.more"],
                    () => _ = state.LoadAsync()));
        };
        _page.After(() => _ = state.LoadAsync());
        var scroller = Gtk.ScrolledWindow.New();
        scroller.SetVexpand(true);
        scroller.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroller.SetChild(page);
        return scroller;
    }

    private static void ClearSearchBox(Gtk.Box box)
    {
        while (box.GetFirstChild() is { } child) box.Remove(child);
    }

    private Gtk.Button SearchItemButton(ViewerSearchItem item)
    {
        var button = SearchButton(_search!.Display(item), () => _search.Open(item));
        if (string.IsNullOrEmpty(item.ThumbnailUrl) || button.GetChild() is not Gtk.Label label) return button;
        button.SetChild(null);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var thumbnail = Gtk.Picture.New();
        thumbnail.SetCanShrink(true);
        thumbnail.SetContentFit(item.IsShort ? Gtk.ContentFit.Contain : Gtk.ContentFit.Cover);
        var frame = Gtk.Overlay.New();
        var size = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        size.SetSizeRequest(96, 54);
        frame.SetChild(size);
        frame.AddOverlay(thumbnail);
        frame.SetMeasureOverlay(thumbnail, false);
        label.SetHexpand(true);
        label.SetLines(2);
        label.SetEllipsize(Pango.EllipsizeMode.End);
        row.Append(frame);
        row.Append(label);
        button.SetChild(row);
        _ = LoadThumbnailAsync(thumbnail, item.ThumbnailUrl);
        return button;
    }

    private static Gtk.Button SearchButton(string text, Action action)
    {
        var label = Gtk.Label.New(text);
        label.SetHalign(Gtk.Align.Start);
        label.SetWrap(true);
        var button = Gtk.Button.New();
        button.SetChild(label);
        button.OnClicked += (_, _) => action();
        return button;
    }
}
