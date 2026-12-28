using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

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
            MaxWidth = SearchMaxWidth,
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
            FontSize = 26, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis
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
                _navigator.Replace(new Route.Search(route.Query with { Type = item.Type, Format = item.Format,
                    Duration = item.Type == "video" ? route.Query.Duration : null }));
        };
        page.Children.Add(filter);
        var advanced = new StackPanel { Spacing = 8 };
        foreach (var definition in ViewerSearchFilters.All)
        {
            if (definition.Key == "duration" && route.Query.Type is not (null or "video")) continue;
            var option = new ComboBox { Header = _localizer["viewer.search.filter." + definition.Key] };
            foreach (var value in definition.Options)
                option.Items.Add(_localizer["viewer.search.filter." + definition.Key + "." + value]);
            option.SelectedIndex = Array.IndexOf(definition.Options, definition.Selected(route.Query));
            option.SelectionChanged += (_, _) =>
            {
                if (option.SelectedIndex >= 0)
                    _navigator.Replace(new Route.Search(definition.Apply(route.Query, definition.Options[option.SelectedIndex])));
            };
            advanced.Children.Add(option);
        }
        page.Children.Add(new Expander
        {
            Header = _localizer["viewer.search.filters"],
            Content = advanced,
            IsExpanded = route.Query.Sort != null || route.Query.Date != null || route.Query.Language != null
                || route.Query.Duration != null || route.Query.Verified
        });

        var results = new StackPanel { Spacing = 8 };
        page.Children.Add(results);
        state.Changed += () =>
        {
            results.Children.Clear();
            AddViewerGrid(results, state.Items.Select(item => SearchResultCard(item)));
            if (state.Loading || state.Failed)
                results.Children.Add(new TextBlock { Text = _localizer[state.Loading ? "viewer.search.loading" : "viewer.search.error"] });
            if (state.Empty)
            {
                var heading = ExploreHeading(_localizer["viewer.search.empty"]);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
                results.Children.Add(heading);
                if (route.Query.Text.Length > 0)
                    results.Children.Add(new TextBlock { Text = _search!.NoMatch(route.Query.Text), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis });
                if (state.Filtered)
                    results.Children.Add(SearchButton(_localizer["viewer.search.clearFilters"], () => _navigator.Replace(new Route.Search(state.Cleared))));
                if (state.Channels.Count > 0)
                {
                    results.Children.Add(ExploreHeading(_localizer["viewer.explore.channels"]));
                    AddViewerGrid(results, state.Channels.Select(c => DiscoveryButton(c.Title.For(_localizer.Language), () => _search!.Open(c))));
                }
                if (state.Topics.Count > 0)
                {
                    results.Children.Add(ExploreHeading(_localizer["viewer.explore.categories"]));
                    AddViewerGrid(results, state.Topics.Select(t => DiscoveryButton(t.Title.For(_localizer.Language), () => state.Discovery.Browse(t))));
                }
            }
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

    private FrameworkElement SearchResultCard(ViewerSearchItem item)
    {
        if (item.Type != "channel" || item.Id is not { } id || SubscribeButton(id) is not { } subscribe) return SearchItemButton(item);
        var card = new StackPanel { Spacing = 6 };
        card.Children.Add(SearchItemButton(item));
        card.Children.Add(subscribe);
        return card;
    }

    private Button SearchItemButton(ViewerSearchItem item, Action? open = null)
    {
        var title = item.Title.For(_localizer.Language);
        var button = SearchButton(title, open ?? (() => _search!.Open(item)));
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        var body = new StackPanel { Spacing = 6 };
        if (item.Type == "channel")
            body.Children.Add(ViewerAvatar(title, item.ThumbnailUrl, 92));
        else if (Uri.TryCreate(item.ThumbnailUrl, UriKind.Absolute, out var thumbnail))
        {
            var art = new Grid { Height = 142, MinWidth = 0 };
            if (item.Type == "playlist")
            {
                art.Children.Add(new Border
                {
                    Background = SystemBrushes.Brush(global::Windows.UI.Color.FromArgb(255, 69, 102, 112), HighContrastRole.Window),
                    CornerRadius = new CornerRadius(8), Margin = new Thickness(9, 0, 9, 5),
                });
            }
            var picture = new Image
            {
                Source = new BitmapImage(thumbnail), Stretch = item.IsShort ? Stretch.Uniform : Stretch.UniformToFill,
                Height = art.Height, HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            art.Children.Add(new Border
            {
                Child = picture, CornerRadius = new CornerRadius(8),
                Margin = item.Type == "playlist" ? new Thickness(0, 7, 0, 0) : new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            });
            var badge = item.Type == "live" ? _localizer["viewer.card.live"] : item.Duration is { } duration ? _localizer.Duration(duration) :
                item.Type == "playlist" && item.Count is { } count ? _localizer.CountNoun(count, "viewer.card.videos") : null;
            if (badge != null)
                art.Children.Add(new Border
                {
                    Background = SystemBrushes.Brush(global::Windows.UI.Color.FromArgb(215, 12, 24, 32), HighContrastRole.Window),
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(5),
                    VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right,
                    Child = new TextBlock { Text = badge, Foreground = SystemBrushes.Brush(Microsoft.UI.Colors.White, HighContrastRole.Text) },
                });
            body.Children.Add(art);
        }
        else if (item.Type == "category")
        {
            body.Children.Add(new Border
            {
                Height = 96, CornerRadius = new CornerRadius(8),
                Background = SystemBrushes.Brush(global::Windows.UI.Color.FromArgb(255, 20, 62, 78), HighContrastRole.Window),
                Child = new TextBlock
                {
                    Text = ViewerExploreViewModel.CategoryIcon(item.Id), FontSize = 34,
                    Foreground = SystemBrushes.Brush(Microsoft.UI.Colors.White, HighContrastRole.Text),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
        }
        var heading = new TextBlock
        {
            Text = title, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var metadata = _search!.CardMetadata(item);
        var isVideo = item.Type is "video" or "live";
        if (isVideo)
            body.Children.Add(CardText(heading, ChannelCredit.Of(item) is { } credit ? CreditLine(credit) : VideoAttribution(_search.CardSubtitle(item) ?? "", item.AvatarUrl),
                new TextBlock { Text = metadata, TextTrimming = TextTrimming.CharacterEllipsis }.Dim(0.75), body.Spacing));
        else body.Children.Add(heading);
        if (!isVideo && _search.CardSubtitle(item) is { Length: > 0 } subtitle)
        {
            var attribution = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            attribution.Children.Add(new TextBlock { Text = subtitle, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(attribution);
        }
        if (!isVideo && metadata.Length > 0 && item.Type != "playlist") body.Children.Add(new TextBlock { Text = metadata, TextWrapping = TextWrapping.Wrap }.Dim(0.75));
        button.Content = body;
        AutomationName(button, _localizer.Join(title, _search.CardSubtitle(item), metadata,
            item.Duration is { } seconds ? _localizer.Duration(seconds) : null));
        return button;
    }

    /// <summary>The channel's picture and name on one line, which stays there when the video names no channel.</summary>
    private static FrameworkElement VideoAttribution(string channel, string? avatar)
    {
        const int size = 24;
        var row = new Grid { ColumnSpacing = 6, MinHeight = size };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (channel.Length > 0) row.Children.Add(ViewerAvatar(channel, avatar, size));
        var name = InRoom(new TextBlock { Text = channel, TextTrimming = TextTrimming.CharacterEllipsis }, 1);
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        return row;
    }

    private static FrameworkElement ViewerAvatar(string name, string? url, int size)
    {
        var art = new Grid();
        art.Children.Add(new TextBlock
        {
            Text = Initials.FirstLetter(name), FontSize = size / 2d, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = SystemBrushes.Brush(Microsoft.UI.Colors.White, HighContrastRole.Text),
        });
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            art.Children.Add(new Image { Source = new BitmapImage(uri), Stretch = Stretch.UniformToFill });
        return new Border
        {
            Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center,
            CornerRadius = new CornerRadius(size / 2d), Child = art,
            Background = SystemBrushes.Brush(global::Windows.UI.Color.FromArgb(255, 21, 86, 104), HighContrastRole.Window),
        };
    }

    private static void AddViewerGrid(StackPanel parent, IEnumerable<FrameworkElement> cards)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for (var column = 0; column < 3; column++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var card in cards)
        {
            var index = grid.Children.Count;
            if (index % 3 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(card, index / 3);
            Grid.SetColumn(card, index % 3);
            grid.Children.Add(card);
        }
        if (grid.Children.Count > 0) parent.Children.Add(grid);
    }

    private static Button DiscoveryButton(string label, Action action)
    {
        var button = SearchButton(label, action);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        return button;
    }

    private static Button SearchButton(string label, Action action)
    {
        var button = new Button { Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap } };
        button.Click += (_, _) => action();
        return button;
    }
}
