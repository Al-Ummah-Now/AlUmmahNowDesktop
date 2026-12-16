using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    private readonly ViewerSearchViewModel? _search;
    private CancellationTokenSource? _searchView;
    private CancellationTokenSource? _suggestionRequest;

    private void ResetSearchView()
    {
        _suggestionRequest?.Cancel();
        _searchView?.Cancel();
        _searchView?.Dispose();
        _searchView = null;
    }

    private AutoSuggestBox BuildSearchBox()
    {
        var box = new AutoSuggestBox
        {
            PlaceholderText = _localizer["viewer.search"],
            QueryIcon = new SymbolIcon(Symbol.Find),
            Text = (_navigator.Current as Route.Search)?.Query.Text ?? "",
            Margin = new Thickness(12, 0, 12, 0),
            MaxWidth = 480,
            MaxSuggestionListHeight = 360,
            UpdateTextOnSelect = false,
            DisplayMemberPath = nameof(Suggestion.Label)
        };
        AutomationName(box, _localizer["viewer.search"]);
        box.GotFocus += (_, _) => CrashLog.Observe(UpdateSuggestionsAsync(box), "viewer search suggestions");
        box.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                CrashLog.Observe(UpdateSuggestionsAsync(box), "viewer search suggestions");
        };
        box.QuerySubmitted += (_, args) =>
        {
            _suggestionRequest?.Cancel();
            if (args.ChosenSuggestion is Suggestion suggestion)
            {
                if (suggestion.Item == null)
                {
                    _search!.ClearRecent();
                    box.ItemsSource = null;
                }
                else _search!.Open(suggestion.Item);
            }
            else _search!.Submit(args.QueryText);
        };
        return box;
    }

    private async Task UpdateSuggestionsAsync(AutoSuggestBox box)
    {
        _suggestionRequest?.Cancel();
        using var request = _suggestionRequest = new CancellationTokenSource();
        try
        {
            var items = await _search!.SuggestAsync(box.Text, request.Token);
            if (request.IsCancellationRequested) return;
            var suggestions = items.Select(item => new Suggestion(_search.Display(item), item)).ToList();
            if (string.IsNullOrWhiteSpace(box.Text) && suggestions.Count > 0)
                suggestions.Add(new Suggestion(_localizer["viewer.search.clear"], null));
            box.ItemsSource = suggestions;
            box.IsSuggestionListOpen = suggestions.Count > 0;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_suggestionRequest, request)) _suggestionRequest = null;
        }
    }

    private sealed record Suggestion(string Label, ViewerSearchItem? Item);

    private FrameworkElement BuildSearchResults(Route.Search route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var state = new ViewerSearchResults(_search!, route.Query, token);
        var page = new StackPanel { Padding = new Thickness(24), Spacing = 12 };
        page.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(route.Query.Text) ? _localizer["viewer.search.results"]
                : _localizer.Format("viewer.search.heading", Localizer.Isolate(route.Query.Text)),
            FontSize = 26,
            TextWrapping = TextWrapping.Wrap
        });

        var filter = new ComboBox { Header = _localizer["viewer.search.type"] };
        foreach (var item in ViewerSearchResults.Filters)
        {
            filter.Items.Add(_localizer["viewer.search.kind." + item.Label]);
            if (item.Type == route.Query.Type && item.Format == route.Query.Format)
                filter.SelectedIndex = filter.Items.Count - 1;
        }
        filter.SelectionChanged += (_, _) =>
        {
            if (filter.SelectedIndex < 0) return;
            var item = ViewerSearchResults.Filters[filter.SelectedIndex];
            if (item.Type != route.Query.Type || item.Format != route.Query.Format)
                _navigator.Push(new Route.Search(route.Query with { Type = item.Type, Format = item.Format }));
        };
        page.Children.Add(filter);
        var results = new StackPanel { Spacing = 8 };
        page.Children.Add(results);
        state.Changed += () =>
        {
            results.Children.Clear();
            foreach (var item in state.Items)
            {
                var result = SearchButton(_search!.Display(item), () => _search.Open(item));
                result.HorizontalAlignment = HorizontalAlignment.Stretch;
                result.HorizontalContentAlignment = HorizontalAlignment.Left;
                results.Children.Add(result);
            }
            if (state.Loading || state.Failed || state.Items.Count == 0)
                results.Children.Add(new TextBlock { Text = _localizer[state.Loading ? "viewer.search.loading" :
                    state.Failed ? "viewer.search.error" : "viewer.search.empty"] });
            if (state.Failed || state.HasMore && !state.Loading)
                results.Children.Add(SearchButton(_localizer[state.Failed ? "viewer.search.retry" : "viewer.search.more"],
                    () => CrashLog.Observe(state.LoadAsync(), "load viewer search")));
        };
        _page.After(() => CrashLog.Observe(state.LoadAsync(), "load viewer search"));
        return new ScrollViewer
        {
            Content = page,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
    }

    private static Button SearchButton(string label, Action action)
    {
        var button = new Button { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } };
        button.Click += (_, _) => action();
        return button;
    }
}
