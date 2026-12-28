using AlUmmahNow.App.Credits;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;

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

    private Gtk.Box BuildSearchBox()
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
        title.SetEllipsize(Pango.EllipsizeMode.End);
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
            if (args.Pspec.GetName() != "selected" || filter.GetSelected() >= filters.Length) return;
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
            AddViewerGrid(results, state.Items.Select(item => SearchResultCard(item)));
            if (state.Loading || state.Failed)
                results.Append(Gtk.Label.New(_localizer[state.Loading ? "viewer.search.loading" : "viewer.search.error"]));
            if (state.Empty)
            {
                var heading = ExploreHeading(_localizer["viewer.search.empty"]);
                heading.AccessibleRole = Gtk.AccessibleRole.Heading;
                results.Append(heading);
                if (route.Query.Text.Length > 0)
                {
                    var explanation = Gtk.Label.New(_search!.NoMatch(route.Query.Text));
                    explanation.SetHalign(Gtk.Align.Start);
                    explanation.SetEllipsize(Pango.EllipsizeMode.End);
                    explanation.SetSingleLineMode(true);
                    results.Append(explanation);
                }
                if (state.Filtered)
                {
                    var clear = SearchButton(_localizer["viewer.search.clearFilters"], () => _navigator.Replace(new Route.Search(state.Cleared)));
                    clear.SetHalign(Gtk.Align.Start);
                    results.Append(clear);
                }
                if (state.Channels.Count > 0)
                {
                    results.Append(ExploreHeading(_localizer["viewer.explore.channels"]));
                    AddViewerGrid(results, state.Channels.Select(c => SearchButton(c.Title.For(_localizer.Language), () => _search!.Open(c))));
                }
                if (state.Topics.Count > 0)
                {
                    results.Append(ExploreHeading(_localizer["viewer.explore.categories"]));
                    AddViewerGrid(results, state.Topics.Select(t => SearchButton(t.Title.For(_localizer.Language), () => state.Discovery.Browse(t))));
                }
            }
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

    private Gtk.Widget SearchResultCard(ViewerSearchItem item)
    {
        if (item.Type != "channel" || item.Id is not { } id || SubscribeButton(id) is not { } subscribe) return SearchItemButton(item);
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        card.Append(SearchItemButton(item));
        card.Append(subscribe);
        return card;
    }

    private Gtk.Button SearchItemButton(ViewerSearchItem item, Action? open = null)
    {
        var title = item.Title.For(_localizer.Language);
        var button = SearchButton(title, open ?? (() => _search!.Open(item)));
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        if (item.Type == "channel")
            body.Append(ViewerAvatar(title, item.ThumbnailUrl, 92));
        else if (!string.IsNullOrEmpty(item.ThumbnailUrl))
        {
            var frame = Gtk.Overlay.New();
            var slot = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
            slot.SetSizeRequest(0, 142);
            frame.SetChild(slot);
            if (item.Type == "playlist")
            {
                slot.AddCssClass("card");
                slot.SetMarginStart(8);
                slot.SetMarginEnd(8);
                slot.SetMarginBottom(5);
            }
            var picture = Gtk.Picture.New();
            picture.SetCanShrink(true);
            if (item.Type == "playlist") picture.SetMarginTop(7);
            picture.SetContentFit(item.IsShort ? Gtk.ContentFit.Contain : Gtk.ContentFit.Cover);
            frame.AddOverlay(picture);
            frame.SetMeasureOverlay(picture, false);
            _ = LoadThumbnailAsync(picture, item.ThumbnailUrl);
            var badge = item.Type == "live" ? _localizer["viewer.card.live"] : item.Duration is { } duration ? _localizer.Duration(duration) :
                item.Type == "playlist" && item.Count is { } count ? _localizer.CountNoun(count, "viewer.card.videos") : null;
            if (badge != null)
            {
                var label = Gtk.Label.New(badge);
                label.SetHalign(Gtk.Align.End);
                label.SetValign(Gtk.Align.End);
                label.SetMarginEnd(5);
                label.SetMarginBottom(5);
                label.AddCssClass("caption-overlay");
                frame.AddOverlay(label);
            }
            body.Append(frame);
        }
        else if (item.Type == "category")
        {
            var icon = Gtk.Label.New(ViewerExploreViewModel.CategoryIcon(item.Id));
            icon.SetSizeRequest(-1, 96);
            icon.AddCssClass("viewer-category-art");
            body.Append(icon);
        }
        var heading = ExploreHeading(title, "title-4");
        heading.SetLines(2);
        heading.SetEllipsize(Pango.EllipsizeMode.End);
        var metadata = _search!.CardMetadata(item);
        var subtitle = _search.CardSubtitle(item) ?? "";
        if (item.Type is "video" or "live")
        {
            // The title fills the card: at its own natural width GTK splits a short one over two half-empty lines
            heading.SetHalign(Gtk.Align.Fill);
            heading.SetXalign(0);
            heading.SetYalign(0);
            if (ChannelCredit.Of(item) is { } credit)
            {
                var (names, first) = CreditLine(credit);
                body.Append(CardText(heading, names, first, OneLine(metadata), body.GetSpacing()));
                AccessibleName.Set(button, _localizer.Join(title, credit.Text(_localizer).Line, metadata));
                button.SetChild(body);
                button.SetHexpand(true);
                return button;
            }
            var attribution = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            if (subtitle.Length > 0) attribution.Append(ViewerAvatar(subtitle, item.AvatarUrl, 24));
            var channel = OneLine(subtitle);
            attribution.Append(channel);
            body.Append(CardText(heading, attribution, channel, OneLine(metadata), body.GetSpacing()));
            button.SetChild(body);
            button.SetHexpand(true);
            return button;
        }
        body.Append(heading);
        if (subtitle.Length > 0) body.Append(ExploreHeading(subtitle, "dim-label"));
        if (metadata.Length > 0 && item.Type != "playlist") body.Append(ExploreHeading(metadata, "dim-label"));
        button.SetChild(body);
        button.SetHexpand(true);
        return button;
    }

    private Gtk.Widget ViewerAvatar(string name, string? url, int size)
    {
        var avatar = Adw.Avatar.New(size, Initials.FirstLetter(name), true);
        avatar.SetHalign(Gtk.Align.Center);
        if (!string.IsNullOrEmpty(url)) _ = LoadAvatar();
        return avatar;

        async Task LoadAvatar()
        {
            var picture = Gtk.Picture.New();
            await LoadThumbnailAsync(picture, url!);
            if (picture.GetPaintable() is { } image) avatar.SetCustomImage(image);
        }
    }

    private static Gtk.Label OneLine(string text)
    {
        var label = Gtk.Label.New(text);
        label.SetHalign(Gtk.Align.Start);
        label.SetEllipsize(Pango.EllipsizeMode.End);
        label.AddCssClass("dim-label");
        return label;
    }

    private static void AddViewerGrid(Gtk.Box parent, IEnumerable<Gtk.Widget> cards)
    {
        var grid = Gtk.Grid.New();
        grid.SetColumnHomogeneous(true);
        grid.SetColumnSpacing(12);
        grid.SetRowSpacing(12);
        var index = 0;
        foreach (var card in cards)
        {
            grid.Attach(card, index % 3, index / 3, 1, 1);
            index++;
        }
        if (index == 0) return;
        for (var column = index; column < 3; column++)
        {
            var empty = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
            empty.SetHexpand(true);
            grid.Attach(empty, column, 0, 1, 1);
        }
        parent.Append(grid);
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
