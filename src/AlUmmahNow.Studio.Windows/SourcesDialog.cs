using System.Collections.Specialized;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Posts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Find a source (web QafSourcePicker) in an in-app dialog: the topic, the filters (genre, author, book, death years),
/// the passages with their citation, context, Read in Turath and Insert quotation.
/// </summary>
internal sealed class SourcesDialog
{
    private readonly Localizer _l;
    private readonly SourcePickerViewModel _vm;
    private readonly Action<string> _open;
    private readonly ContentDialog _dialog;
    private readonly Button _search;
    private readonly TextBlock _error = Ui.Text("");
    private readonly TextBlock _insertError = Ui.Text("");
    private readonly TextBlock _empty = Ui.Text("", dim: true);
    private readonly StackPanel _results = new() { Spacing = 12 };
    private readonly List<(CatalogLookup Field, Button Button, TextBlock Error, TextBlock Empty, ComboBox Choices)> _lookups = new();

    public SourcesDialog(Localizer l, SourcePickerViewModel vm, Action<string> open, XamlRoot root)
    {
        _l = l;
        _vm = vm;
        _open = open;
        var page = new StackPanel { Spacing = 12, MinWidth = 640 };
        page.Children.Add(Ui.Text(l["studio.sources.hint"], dim: true));

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var topic = new TextBox { Header = l["studio.sources.topic"], Text = vm.Query, MaxLength = StudioSources.MaxQuery, TextReadingOrder = TextReadingOrder.DetectFromContent };
        AutomationProperties.SetName(topic, l["studio.sources.topic"]);
        AutomationProperties.SetAutomationId(topic, "SourcesTopic");
        topic.TextChanged += (_, _) => vm.Query = topic.Text;
        topic.KeyDown += (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Ui.Observe(vm.SearchAsync(), "SearchAsync");
        };
        row.Children.Add(topic);
        _search = Ui.Button(l["studio.sources.search"], () => vm.SearchAsync(), accent: true, id: "SourcesSearch");
        _search.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_search, 1);
        row.Children.Add(_search);
        page.Children.Add(row);

        var filters = new StackPanel { Spacing = 10 };
        var genre = new ComboBox
        {
            Header = l["studio.sources.genre"], HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = 0,
            ItemsSource = new[] { l["studio.sources.anyGenre"] }.Concat(StudioSources.Genres.Select(g => l["studio.sources.genre." + g.Value])).ToList(),
        };
        AutomationProperties.SetName(genre, l["studio.sources.genre"]);
        genre.SelectionChanged += (_, _) => vm.Genre = genre.SelectedIndex <= 0 ? null : StudioSources.Genres[genre.SelectedIndex - 1].Key;
        filters.Children.Add(genre);
        filters.Children.Add(Ui.Text(l["studio.sources.lookupHint"], dim: true));
        var catalog = new Grid { ColumnSpacing = 12 };
        catalog.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        catalog.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        catalog.Children.Add(Lookup(vm.Author, l["studio.sources.author"]));
        var book = Lookup(vm.Book, l["studio.sources.book"]);
        Grid.SetColumn(book, 1);
        catalog.Children.Add(book);
        filters.Children.Add(catalog);
        var years = new Grid { ColumnSpacing = 12 };
        years.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        years.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        years.Children.Add(YearBox(l["studio.sources.fromYear"], v => vm.FromYear = v));
        var to = YearBox(l["studio.sources.toYear"], v => vm.ToYear = v);
        Grid.SetColumn(to, 1);
        years.Children.Add(to);
        filters.Children.Add(years);
        page.Children.Add(new Expander
        {
            Header = l["studio.sources.filters"], Content = filters,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });

        _error.Foreground = LanternGlass.Res("StudioDangerBrush");
        _insertError.Foreground = LanternGlass.Res("StudioDangerBrush");
        page.Children.Add(_error);
        page.Children.Add(_insertError);
        page.Children.Add(_empty);
        page.Children.Add(_results);

        _dialog = LanternGlass.Dialog(new ContentDialog
        {
            XamlRoot = root,
            FlowDirection = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = l["studio.sources.find"],
            Content = new ScrollViewer { Content = page, MaxHeight = 620, Padding = new Thickness(0, 0, 12, 0) },
            CloseButtonText = l["common.close"],
            DefaultButton = ContentDialogButton.None,
        }, destructive: false);
        // Wider than the default dialog, as the web's (760)
        _dialog.Resources["ContentDialogMaxWidth"] = 800.0;

        vm.PropertyChanged += OnChanged;
        // A search adds its passages one by one: each gets its card once, nothing is rebuilt
        vm.Results.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null)
            {
                foreach (SourceResult added in e.NewItems) AddCard(added);
                Render();
            }
            else Results();
        };
        vm.Inserted += (_, _) => _dialog.Hide();
        Render();
        Results();
    }

    /// <summary>Opens the dialog; a dialog already open (another ContentDialog) keeps this one from showing.</summary>
    public async Task ShowAsync()
    {
        try
        {
            await _dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Only one ContentDialog can be open at a time.
        }
    }

    private static TextBox YearBox(string header, Action<string> set)
    {
        var box = new TextBox { Header = header, MaxLength = 8 };
        box.InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Number) } };
        AutomationProperties.SetName(box, header);
        box.TextChanged += (_, _) => set(box.Text);
        return box;
    }

    private FrameworkElement Lookup(CatalogLookup field, string label)
    {
        var box = new StackPanel { Spacing = 4 };
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var entry = new TextBox { Header = label, MaxLength = StudioSources.MaxCatalogQuery, TextReadingOrder = TextReadingOrder.DetectFromContent };
        AutomationProperties.SetName(entry, label);
        entry.TextChanged += (_, _) => field.Query = entry.Text;
        entry.KeyDown += (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Ui.Observe(_vm.LookUpAsync(field), "LookUpAsync");
        };
        row.Children.Add(entry);
        var button = Ui.Button(_l["studio.sources.lookup"], () => _vm.LookUpAsync(field));
        button.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        box.Children.Add(row);
        var error = Ui.Text("");
        error.Foreground = LanternGlass.Res("StudioDangerBrush");
        box.Children.Add(error);
        var empty = Ui.Text(_l["studio.sources.emptyCatalog"], dim: true);
        box.Children.Add(empty);
        var choices = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = _l[field.ChooseKey] };
        AutomationProperties.SetName(choices, _l[field.ChooseKey]);
        choices.SelectionChanged += (_, _) =>
        {
            if (field.Choices is not { } list) return;
            var i = choices.SelectedIndex;
            field.Chosen = i >= 1 && i <= list.Count ? list[i - 1] : null;
        };
        box.Children.Add(choices);
        _lookups.Add((field, button, error, empty, choices));
        field.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CatalogLookup.Choices))
            {
                choices.ItemsSource = new[] { _l[field.ChooseKey] }.Concat((field.Choices ?? Array.Empty<QafCandidate>()).Select(_vm.ChoiceText)).ToList();
                choices.SelectedIndex = 0;
            }
            RenderLookups();
        };
        return box;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    private void Render()
    {
        _search.Content = _vm.IsSearching ? _l["studio.sources.searching"] : _l["studio.sources.search"];
        _search.IsEnabled = _vm.CanSearch;
        Ui.Status(_error, _vm.ErrorKey is { } k ? _l[k] : null);
        Ui.Status(_insertError, _vm.InsertErrorKey is { } i ? _l[i] : null);
        Ui.Status(_empty, _vm.IsEmpty ? _l["studio.sources.noResults"] : null);
        RenderLookups();
    }

    private void RenderLookups()
    {
        foreach (var (field, button, error, empty, choices) in _lookups)
        {
            button.Content = field.IsLooking ? _l["studio.sources.searching"] : _l["studio.sources.lookup"];
            button.IsEnabled = field.CanLookUp;
            Ui.Status(error, field.ErrorKey is { } k ? _l[k] : null);
            Shown(empty, field.Choices is { Count: 0 });
            Shown(choices, field.Choices is { Count: > 0 });
        }
    }

    private void Results()
    {
        _results.Children.Clear();
        foreach (var result in _vm.Results) AddCard(result);
        Render();
    }

    private void AddCard(SourceResult result)
    {
        var body = new StackPanel { Spacing = 8 };
        Fill(body, result);
        result.PropertyChanged += (_, _) =>
        {
            body.Children.Clear();
            Fill(body, result);
        };
        _results.Children.Add(LanternGlass.Card(body));
    }

    private static TextBlock Arabic(string text, bool dim) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FlowDirection = FlowDirection.RightToLeft,
        TextAlignment = TextAlignment.Start, Language = "ar",
        Foreground = dim ? LanternGlass.Res("StudioMutedBrush") : LanternGlass.Res("StudioTextBrush"),
    };

    private void Fill(StackPanel card, SourceResult result)
    {
        if (result.CanInsert)
        {
            var link = new HyperlinkButton { Content = new TextBlock { Text = result.Citation, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.DetectFromContent }, Padding = new Thickness(0) };
            link.Click += (_, _) => _open(result.Passage.Url);
            card.Children.Add(link);
        }
        else
        {
            card.Children.Add(new TextBlock { Text = result.Citation, TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        }
        var context = result.IsExpanded ? result.Context : null;
        foreach (var before in context?.Before ?? Array.Empty<QafPassage>()) card.Children.Add(Arabic(before.Text, dim: true));
        card.Children.Add(Arabic(result.Passage.Text, dim: false));
        foreach (var after in context?.After ?? Array.Empty<QafPassage>()) card.Children.Add(Arabic(after.Text, dim: true));
        if (context?.Footnotes is { Length: > 0 } notes)
        {
            card.Children.Add(new TextBlock { Text = _l["studio.sources.footnotes"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            card.Children.Add(Arabic(notes, dim: false));
        }
        if (result.IsExpanded && result.ErrorKey is { } error)
        {
            var problem = Ui.Text(_l[error]);
            problem.Foreground = LanternGlass.Res("StudioDangerBrush");
            card.Children.Add(problem);
        }
        var actions = Ui.Row(8);
        var insert = Ui.Button(_l["studio.sources.insert"], () => _vm.Insert(result), accent: true, id: "SourceInsert");
        insert.IsEnabled = result.CanInsert;
        actions.Children.Add(insert);
        if (result.HasTurath) actions.Children.Add(Ui.Button(_l["studio.sources.readInTurath"], () => _open(result.Passage.TurathUrl)));
        var toggle = Ui.Button(result.IsLoading ? _l["studio.sources.searching"] : _l[result.IsExpanded ? "studio.sources.closeContext" : "studio.sources.context"],
            () => _vm.ToggleContextAsync(result), id: "SourceContext");
        toggle.IsEnabled = !result.IsLoading;
        actions.Children.Add(toggle);
        card.Children.Add(actions);
    }
}
