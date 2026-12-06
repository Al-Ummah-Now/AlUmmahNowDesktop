using System.Collections.Specialized;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Posts;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Find a source (web QafSourcePicker): the topic, the filters (genre, author, book, death years), the passages with
/// their citation, context, Read in Turath and Insert quotation.
/// </summary>
internal sealed class SourcesDialog
{
    private readonly Localizer _l;
    private readonly SourcePickerViewModel _vm;
    private readonly Action<string> _open;
    private readonly Adw.Dialog _dialog = Adw.Dialog.New();
    private readonly Gtk.Button _search;
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Label _insertError = Ui.Label("");
    private readonly Gtk.Label _empty = Ui.Label("", dim: true);
    private readonly Gtk.Box _results = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly List<(CatalogLookup Field, Gtk.Button Button, Gtk.Label Error, Gtk.Label Empty, Gtk.DropDown Choices)> _lookups = new();

    public SourcesDialog(Localizer l, SourcePickerViewModel vm, Action<string> open)
    {
        _l = l;
        _vm = vm;
        _open = open;
        _dialog.SetTitle(l["studio.sources.find"]);
        _dialog.SetContentWidth(760);
        _dialog.SetContentHeight(680);

        var page = Ui.Page(12);
        page.Append(Ui.Label(l["studio.sources.hint"], dim: true));

        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var topic = Gtk.Entry.New();
        topic.SetText(vm.Query);
        topic.SetMaxLength(StudioSources.MaxQuery);
        topic.SetHexpand(true);
        topic.OnChanged += (_, _) => vm.Query = topic.GetText();
        topic.OnActivate += (_, _) => _ = vm.SearchAsync();
        row.Append(topic);
        _search = Ui.Button(l["studio.sources.search"], () => _ = vm.SearchAsync(), "suggested-action");
        row.Append(_search);
        page.Append(Ui.LabelledAbove(l["studio.sources.topic"], row));
        Ui.Named(topic, l["studio.sources.topic"]);

        var filters = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        filters.SetMarginTop(8);
        var genres = new[] { l["studio.sources.anyGenre"] }.Concat(StudioSources.Genres.Select(g => l["studio.sources.genre." + g.Value])).ToArray();
        var genre = Gtk.DropDown.NewFromStrings(genres);
        genre.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected") return;
            var i = (int)genre.GetSelected();
            vm.Genre = i <= 0 ? null : StudioSources.Genres[i - 1].Key;
        };
        filters.Append(Ui.LabelledAbove(l["studio.sources.genre"], genre));
        filters.Append(Ui.Label(l["studio.sources.lookupHint"], dim: true));
        var catalog = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        catalog.SetHomogeneous(true);
        catalog.Append(Lookup(vm.Author, l["studio.sources.author"]));
        catalog.Append(Lookup(vm.Book, l["studio.sources.book"]));
        filters.Append(catalog);
        var years = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        years.SetHomogeneous(true);
        years.Append(Ui.LabelledAbove(l["studio.sources.fromYear"], YearEntry(v => vm.FromYear = v)));
        years.Append(Ui.LabelledAbove(l["studio.sources.toYear"], YearEntry(v => vm.ToYear = v)));
        filters.Append(years);
        // The web's <details>: our Disclosure, whose arrow follows the page's direction
        page.Append(new Disclosure(l, l["studio.sources.filters"], filters).Root);

        _error.AddCssClass("error");
        _insertError.AddCssClass("error");
        page.Append(_error);
        page.Append(_insertError);
        page.Append(_empty);
        page.Append(_results);

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetChild(page);
        scroll.SetVexpand(true);
        var toolbar = Adw.ToolbarView.New();
        toolbar.AddTopBar(Adw.HeaderBar.New());
        toolbar.SetContent(scroll);
        _dialog.SetChild(toolbar);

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
        vm.Inserted += (_, _) => _dialog.Close();
        Render();
        Results();
    }

    public void Present(Gtk.Widget parent) => _dialog.Present(parent);

    private static Gtk.Entry YearEntry(Action<string> set)
    {
        var entry = Gtk.Entry.New();
        entry.SetMaxLength(8);
        entry.SetInputPurpose(Gtk.InputPurpose.Digits);
        entry.OnChanged += (_, _) => set(entry.GetText());
        return entry;
    }

    private Gtk.Widget Lookup(CatalogLookup field, string label)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        var entry = Gtk.Entry.New();
        entry.SetMaxLength(StudioSources.MaxCatalogQuery);
        entry.SetHexpand(true);
        entry.OnChanged += (_, _) => field.Query = entry.GetText();
        entry.OnActivate += (_, _) => _ = _vm.LookUpAsync(field);
        row.Append(entry);
        var button = Ui.Button(_l["studio.sources.lookup"], () => _ = _vm.LookUpAsync(field));
        row.Append(button);
        box.Append(Ui.LabelledAbove(label, row));
        Ui.Named(entry, label);
        var error = Ui.Label("");
        error.AddCssClass("error");
        box.Append(error);
        var empty = Ui.Label(_l["studio.sources.emptyCatalog"], dim: true);
        box.Append(empty);
        var choices = Gtk.DropDown.NewFromStrings(new[] { _l[field.ChooseKey] });
        Ui.Named(choices, _l[field.ChooseKey]);
        choices.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || field.Choices is not { } list) return;
            var i = (int)choices.GetSelected();
            field.Chosen = i >= 1 && i <= list.Count ? list[i - 1] : null;
        };
        box.Append(choices);
        _lookups.Add((field, button, error, empty, choices));
        field.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CatalogLookup.Choices))
            {
                var names = new[] { _l[field.ChooseKey] }.Concat((field.Choices ?? Array.Empty<QafCandidate>()).Select(_vm.ChoiceText)).ToArray();
                choices.SetModel(Gtk.StringList.New(names));
                choices.SetSelected(0);
            }
            RenderLookups();
        };
        return box;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private void Render()
    {
        _search.SetLabel(_vm.IsSearching ? _l["studio.sources.searching"] : _l["studio.sources.search"]);
        _search.SetSensitive(_vm.CanSearch);
        Ui.Status(_error, _vm.ErrorKey is { } k ? _l[k] : null);
        Ui.Status(_insertError, _vm.InsertErrorKey is { } i ? _l[i] : null);
        Ui.Status(_empty, _vm.IsEmpty ? _l["studio.sources.noResults"] : null);
        RenderLookups();
    }

    private void RenderLookups()
    {
        foreach (var (field, button, error, empty, choices) in _lookups)
        {
            button.SetLabel(field.IsLooking ? _l["studio.sources.searching"] : _l["studio.sources.lookup"]);
            button.SetSensitive(field.CanLookUp);
            Ui.Status(error, field.ErrorKey is { } k ? _l[k] : null);
            empty.SetVisible(field.Choices is { Count: 0 });
            choices.SetVisible(field.Choices is { Count: > 0 });
        }
    }

    private void Results()
    {
        Ui.Clear(_results);
        foreach (var result in _vm.Results) AddCard(result);
        Render();
    }

    private void AddCard(SourceResult result)
    {
        var card = Ui.Card(8);
        Fill(card, result);
        result.PropertyChanged += (_, _) =>
        {
            Ui.Clear(card);
            Fill(card, result);
        };
        _results.Append(card);
    }

    private static Gtk.Label Arabic(string text, bool dim)
    {
        var label = Ui.Label(text, dim);
        label.SetSelectable(true);
        label.SetHexpand(true);
        Ui.SetTextDirection(label, rtl: true);
        label.SetXalign(1);
        label.SetJustify(Gtk.Justification.Right);
        return label;
    }

    private void Fill(Gtk.Box card, SourceResult result)
    {
        if (result.CanInsert)
        {
            var link = Gtk.LinkButton.NewWithLabel(result.Passage.Url, result.Citation);
            link.SetHalign(Gtk.Align.Start);
            if (link.GetChild() is Gtk.Label text) text.SetWrap(true);
            link.OnActivateLink += (_, _) =>
            {
                _open(result.Passage.Url);
                return true;
            };
            card.Append(link);
        }
        else
        {
            var citation = Ui.Label(result.Citation);
            citation.AddCssClass("heading");
            card.Append(citation);
        }
        var context = result.IsExpanded ? result.Context : null;
        foreach (var before in context?.Before ?? Array.Empty<QafPassage>()) card.Append(Arabic(before.Text, dim: true));
        card.Append(Arabic(result.Passage.Text, dim: false));
        foreach (var after in context?.After ?? Array.Empty<QafPassage>()) card.Append(Arabic(after.Text, dim: true));
        if (context?.Footnotes is { Length: > 0 } notes)
        {
            card.Append(Ui.Heading(_l["studio.sources.footnotes"]));
            card.Append(Arabic(notes, dim: false));
        }
        if (result.IsExpanded && result.ErrorKey is { } error)
        {
            var problem = Ui.Label(_l[error]);
            problem.AddCssClass("error");
            card.Append(problem);
        }
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var insert = Ui.Button(_l["studio.sources.insert"], () => _vm.Insert(result), "suggested-action");
        insert.SetSensitive(result.CanInsert);
        actions.Append(insert);
        if (result.HasTurath) actions.Append(Ui.Button(_l["studio.sources.readInTurath"], () => _open(result.Passage.TurathUrl)));
        var toggle = Ui.Button(result.IsLoading ? _l["studio.sources.searching"] : _l[result.IsExpanded ? "studio.sources.closeContext" : "studio.sources.context"],
            () => _ = _vm.ToggleContextAsync(result));
        toggle.SetSensitive(!result.IsLoading);
        actions.Append(toggle);
        card.Append(actions);
    }
}
