using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Web Studio's "Edit selected" panel as a dialog: tick fields (live rename preview), review, run with progress and
/// Stop, then the result with retry and a 24-hour Undo. The dialog's own buttons change with the step (Review, Apply
/// and Close are its gold default); it cannot close while a run or an undo is in flight.
/// </summary>
internal sealed class BulkEditDialog
{
    private readonly Localizer _l;
    private readonly BulkEditViewModel _vm;
    private readonly IReadOnlyList<StudioPlaylist> _playlists;
    private readonly Func<string, Task<StudioPlaylist?>> _createPlaylist;
    private readonly ContentDialog _dialog;
    private readonly XamlRoot _root;
    private readonly StackPanel _body = new() { Spacing = 12 };
    private readonly StackPanel _preview = new() { Spacing = 4 };
    private readonly TextBlock _summary = Ui.Text("", dim: true);
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush") };
    private FrameworkElement? _form;

    public BulkEditDialog(Localizer l, BulkEditViewModel vm, IReadOnlyList<StudioPlaylist> playlists, Func<string, Task<StudioPlaylist?>> createPlaylist, XamlRoot root)
    {
        _l = l;
        _vm = vm;
        _playlists = playlists.ToList();
        _createPlaylist = createPlaylist;
        _root = root;
        _dialog = LanternGlass.Dialog(new ContentDialog
        {
            FlowDirection = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = l.Format("studio.bulk.panelTitle", vm.Count),
            Content = new ScrollViewer { Content = _body, MinWidth = 560, MaxHeight = 560, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = l["studio.bulk.review"],
            CloseButtonText = l["studio.bulk.cancel"],
        }, destructive: false);
        _dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        // Review and Apply move to the next step, Back and Stop act: the dialog stays
        _dialog.PrimaryButtonClick += (sender, e) =>
        {
            switch (_vm.Step)
            {
                case BulkStep.Form:
                    e.Cancel = true;
                    _vm.ReviewChanges();
                    break;
                case BulkStep.Confirm:
                    e.Cancel = true;
                    Ui.Observe(_vm.ApplyAsync(), "ApplyAsync");
                    break;
            }
        };
        _dialog.SecondaryButtonClick += (sender, e) =>
        {
            e.Cancel = true;
            if (_vm.Step == BulkStep.Confirm) _vm.Back();
            else if (_vm.Step == BulkStep.Running) _vm.Stop();
        };
        _dialog.Closing += (sender, e) =>
        {
            // Escape while it runs: the run goes on, and so does the dialog
            if (_vm.Step == BulkStep.Running || _vm.Undoing) e.Cancel = true;
        };
        _error.Visibility = Visibility.Collapsed;
        _vm.PropertyChanged += (sender, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(BulkEditViewModel.Step):
                case nameof(BulkEditViewModel.Undone):
                case nameof(BulkEditViewModel.Undoing):
                case nameof(BulkEditViewModel.TermsRequired):
                    Render();
                    break;
                case nameof(BulkEditViewModel.Done):
                    if (_vm.Step == BulkStep.Running) Render();
                    break;
                case nameof(BulkEditViewModel.Preview): RenderPreview(); break;
                case nameof(BulkEditViewModel.CanReview): _dialog.IsPrimaryButtonEnabled = _vm.Step != BulkStep.Form || _vm.CanReview; break;
                case nameof(BulkEditViewModel.ErrorKey): Ui.Status(_error, _vm.ErrorKey is { } k ? _l[k] : null); break;
            }
        };
        Render();
    }

    /// <summary>Returns whether the dialog opened, after it closes.</summary>
    public Task<bool> ShowAsync() => DialogAvailability.WasShownAsync(_dialog, _root);

    /// <summary>The dialog's own buttons for a step; an empty text hides one.</summary>
    private void Buttons(string primary, string secondary, string close, bool primaryOn = true)
    {
        _dialog.PrimaryButtonText = primary;
        _dialog.SecondaryButtonText = secondary;
        _dialog.CloseButtonText = close;
        _dialog.IsPrimaryButtonEnabled = primaryOn;
    }

    private void Render()
    {
        _body.Children.Clear();
        switch (_vm.Step)
        {
            case BulkStep.Form:
                _body.Children.Add(Ui.Text(_l["studio.bulk.panelIntro"], dim: true));
                _form ??= BuildForm();
                _body.Children.Add(_form);
                _body.Children.Add(_error);
                Buttons(_l["studio.bulk.review"], "", _l["studio.bulk.cancel"], _vm.CanReview);
                break;
            case BulkStep.Confirm:
                RenderConfirm();
                Buttons(_l["studio.bulk.confirmApply"], _l["studio.bulk.back"], "");
                break;
            case BulkStep.Running:
            {
                var text = _l.Format("studio.bulk.progress", _vm.Done, _vm.Total);
                _body.Children.Add(Ui.Text(text));
                var bar = new ProgressBar { Maximum = Math.Max(1, _vm.Total), Value = _vm.Done };
                AutomationProperties.SetName(bar, text);
                _body.Children.Add(bar);
                Buttons("", _l["studio.bulk.cancelRun"], "");
                break;
            }

            case BulkStep.Result:
                RenderResult();
                break;
        }
    }

    // ---- Form ----------------------------------------------------------------------------------------------------------

    private FrameworkElement BuildForm()
    {
        var box = new StackPanel { Spacing = 10 };
        foreach (var field in BulkEditViewModel.Fields)
        {
            var tick = new CheckBox { Content = _l.Format("studio.bulk.changeField", FieldName(field)) };
            var content = FieldContent(field);
            content.Margin = new Thickness(28, 0, 0, 0);
            content.Visibility = Visibility.Collapsed;
            tick.Click += (_, _) =>
            {
                var on = tick.IsChecked == true;
                content.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                _vm.Tick(field, on);
            };
            var card = Ui.Card(6);
            card.Children.Add(tick);
            card.Children.Add(content);
            box.Children.Add(card);
        }

        return box;
    }

    private string FieldName(BulkField f) => _l["studio.bulk.fields." + f.ToString().ToLowerInvariant()];

    private StackPanel FieldContent(BulkField f)
    {
        var box = new StackPanel { Spacing = 8 };
        switch (f)
        {
            case BulkField.Title: TitleContent(box); break;
            case BulkField.Description:
                foreach (var language in BulkRename.Languages)
                {
                    var state = _vm.Description[language];
                    var on = new CheckBox { Content = _l["studio.bulk.fields.description" + (language == "ar" ? "Ar" : "En")], IsChecked = state.Enabled };
                    var mode = Choice(_l["studio.bulk.fields.descriptionMode"], BulkEditViewModel.DescriptionModes.Select(m => _l["studio.bulk.fields." + m]).ToList(),
                        BulkEditViewModel.DescriptionModes.ToList().IndexOf(state.Mode), i => state.Mode = BulkEditViewModel.DescriptionModes[i]);
                    var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, Text = state.Text, FlowDirection = Direction(language) };
                    AutomationProperties.SetName(text, _l["studio.bulk.fields.description" + (language == "ar" ? "Ar" : "En")]);
                    text.TextChanged += (_, _) =>
                    {
                        state.Text = text.Text;
                        _vm.Changed();
                    };
                    var inner = new StackPanel { Spacing = 6, Visibility = state.Enabled ? Visibility.Visible : Visibility.Collapsed };
                    inner.Children.Add(mode);
                    inner.Children.Add(text);
                    on.Click += (_, _) =>
                    {
                        state.Enabled = on.IsChecked == true;
                        inner.Visibility = state.Enabled ? Visibility.Visible : Visibility.Collapsed;
                        _vm.Changed();
                    };
                    box.Children.Add(on);
                    box.Children.Add(inner);
                }

                break;
            case BulkField.Category:
            {
                var categories = StudioCatalog.Categories.ToList();
                box.Children.Add(Choice(null, categories.Select(c => _l["studio.category." + c]).Prepend(_l["studio.bulk.fields.categoryPlaceholder"]).ToList(), 0,
                    i => _vm.Category = i == 0 ? "" : categories[i - 1], FieldName(f)));
                break;
            }

            case BulkField.Language:
            {
                var languages = StudioCatalog.Languages.ToList();
                box.Children.Add(Choice(null, languages.Select(c => _l["studio.language." + c]).ToList(), Math.Max(0, languages.IndexOf(_vm.Language)), i => _vm.Language = languages[i], FieldName(f)));
                break;
            }

            case BulkField.Visibility:
                box.Children.Add(Choice(null, BulkEditViewModel.Visibilities.Select(v => _l["studio.bulk.fields." + v]).ToList(), 2, i => _vm.Visibility = BulkEditViewModel.Visibilities[i], FieldName(f)));
                break;
            case BulkField.Playlists: PlaylistContent(box); break;
            case BulkField.Tags:
            {
                box.Children.Add(Choice(_l["studio.bulk.fields.tagsMode"], new[] { _l["studio.bulk.fields.tagsAdd"], _l["studio.bulk.fields.tagsRemove"], _l["studio.bulk.fields.tagsReplace"] }, 0,
                    i => _vm.TagsMode = BulkEditViewModel.TagModes[i]));
                var tags = new TextBox { PlaceholderText = _l["studio.upload.tags"] };
                AutomationProperties.SetName(tags, _l["studio.upload.tags"]);
                tags.TextChanged += (_, _) =>
                {
                    _vm.Tags = tags.Text;
                    _vm.Changed();
                };
                box.Children.Add(tags);
                break;
            }

            case BulkField.Comments:
                box.Children.Add(Choice(null, new[] { _l["studio.bulk.fields.commentsOn"], _l["studio.bulk.fields.commentsHeld"], _l["studio.bulk.fields.commentsOff"] }, 0,
                    i => _vm.Comments = BulkEditViewModel.CommentModes[i], FieldName(f)));
                break;
        }

        return box;
    }

    private static FlowDirection Direction(string language) => language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    private ComboBox Choice(string? header, IReadOnlyList<string> options, int selected, Action<int> chosen, string? name = null)
    {
        var box = new ComboBox { ItemsSource = options.ToList(), SelectedIndex = Math.Max(0, selected), MinWidth = 220 };
        if (header != null) box.Header = header;
        if ((name ?? header) is { } n) AutomationProperties.SetName(box, n);
        box.SelectionChanged += (_, _) =>
        {
            chosen(Math.Max(0, box.SelectedIndex));
            _vm.Changed();
        };
        return box;
    }

    private void TitleContent(StackPanel box)
    {
        var r = _vm.Rename;
        box.Children.Add(Ui.Text(_l["studio.bulk.rename.languages"]));
        box.Children.Add(Ui.Text(_l["studio.bulk.rename.languagesHint"], dim: true));
        foreach (var language in BulkRename.Languages)
        {
            var on = new CheckBox { Content = _l["studio.bulk.rename.lang" + (language == "ar" ? "Ar" : "En")], IsChecked = r.Languages.Contains(language) };
            var rule = RuleContent(language);
            rule.Margin = new Thickness(28, 0, 0, 0);
            rule.Visibility = on.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            on.Click += (_, _) =>
            {
                var active = on.IsChecked == true;
                if (active && !r.Languages.Contains(language)) r.Languages.Add(language);
                if (!active) r.Languages.Remove(language);
                r.Languages.Sort(StringComparer.Ordinal);
                rule.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                _vm.Changed();
            };
            box.Children.Add(on);
            box.Children.Add(rule);
        }

        // Numbering both languages share
        box.Children.Add(Ui.Heading(_l["studio.bulk.numberingShared"]));
        var numbers = Ui.Row(12);
        numbers.Children.Add(Number(_l["studio.bulk.rename.start"], -9999, 99999, r.Start, v => r.Start = v));
        numbers.Children.Add(Number(_l["studio.bulk.rename.step"], -999, 999, r.Step, v => r.Step = v));
        numbers.Children.Add(Number(_l["studio.bulk.rename.pad"], 1, 9, r.Pad, v => r.Pad = v));
        box.Children.Add(numbers);
        box.Children.Add(Choice(_l["studio.bulk.rename.arabicDigits"], new[] { _l.Format("studio.bulk.rename.digitsLatin", "1", "2", "3"), _l["studio.bulk.rename.digitsArabic"] },
            r.ArabicIndicDigits ? 1 : 0, i => r.ArabicIndicDigits = i == 1));

        box.Children.Add(Ui.Heading(_l["studio.bulk.rename.preview"]));
        box.Children.Add(Ui.Text(_l["studio.bulk.rename.previewCaption"], dim: true));
        box.Children.Add(_summary);
        box.Children.Add(_preview);
        RenderPreview();
    }

    private NumberBox Number(string header, int min, int max, int value, Action<int> set)
    {
        var number = new NumberBox { Header = header, Minimum = min, Maximum = max, Value = value, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, MinWidth = 110 };
        number.ValueChanged += (sender, e) =>
        {
            if (double.IsNaN(e.NewValue)) return;
            set((int)Math.Round(e.NewValue));
            _vm.Changed();
        };
        return number;
    }

    private StackPanel RuleContent(string language)
    {
        var rule = _vm.Rename.Rules[language];
        var box = new StackPanel { Spacing = 6 };
        var pattern = new StackPanel { Spacing = 6 };
        var replace = new StackPanel { Spacing = 6 };
        var affix = new StackPanel { Spacing = 6 };
        var casing = new StackPanel { Spacing = 6 };
        var panes = new[] { pattern, replace, affix, casing };
        void Show()
        {
            for (var i = 0; i < panes.Length; i++) panes[i].Visibility = (int)rule.Mode == i ? Visibility.Visible : Visibility.Collapsed;
        }

        box.Children.Add(Choice(_l["studio.bulk.rename.modeLabel"], new[] { _l["studio.bulk.rename.modePattern"], _l["studio.bulk.rename.modeReplace"], _l["studio.bulk.rename.modeAffix"], _l["studio.bulk.rename.modeCase"] },
            (int)rule.Mode, i =>
            {
                rule.Mode = (BulkRename.Mode)i;
                Show();
            }));

        var patternBox = TextEntry(_l["studio.bulk.rename.pattern"], rule.Pattern, language, v => rule.Pattern = v);
        pattern.Children.Add(patternBox);
        // Buttons of their own widths, scrolling sideways when narrow (a wrap grid gives every cell the first one's size)
        var tokens = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (token, key) in new[] { ("{n}", "tokenN"), ("{title}", "tokenTitle"), ("{filename}", "tokenFilename"), ("{date}", "tokenDate"), ("{channel}", "tokenChannel") })
        {
            var b = Ui.Button(_l["studio.bulk.rename." + key], () =>
            {
                var at = Math.Clamp(patternBox.SelectionStart, 0, patternBox.Text.Length);
                patternBox.Text = patternBox.Text.Insert(at, token);
                patternBox.SelectionStart = at + token.Length;
                patternBox.Focus(FocusState.Programmatic);
            }, name: _l.Format("studio.bulk.rename.insertToken", token));
            b.Margin = new Thickness(0, 0, 6, 6);
            tokens.Children.Add(b);
        }

        pattern.Children.Add(Sideways(tokens));
        pattern.Children.Add(Ui.Text(_l["studio.bulk.rename.patternHint"], dim: true));
        replace.Children.Add(TextEntry(_l["studio.bulk.rename.find"], rule.Find, language, v => rule.Find = v));
        replace.Children.Add(TextEntry(_l["studio.bulk.rename.replaceWith"], rule.Replace, language, v => rule.Replace = v));
        var ignore = new CheckBox { Content = _l["studio.bulk.rename.ignoreCase"], IsChecked = rule.IgnoreCase };
        ignore.Click += (_, _) =>
        {
            rule.IgnoreCase = ignore.IsChecked == true;
            _vm.Changed();
        };
        replace.Children.Add(ignore);
        affix.Children.Add(TextEntry(_l["studio.bulk.rename.prefix"], rule.Prefix, language, v => rule.Prefix = v));
        affix.Children.Add(TextEntry(_l["studio.bulk.rename.suffix"], rule.Suffix, language, v => rule.Suffix = v));
        casing.Children.Add(Choice(_l["studio.bulk.rename.caseMode"], new[] { _l["studio.bulk.rename.caseUpper"], _l["studio.bulk.rename.caseLower"], _l["studio.bulk.rename.caseTitle"], _l["studio.bulk.rename.caseSentence"] },
            (int)rule.Case, i => rule.Case = (BulkRename.CaseMode)i));
        foreach (var pane in panes) box.Children.Add(pane);
        Show();
        return box;
    }

    private TextBox TextEntry(string header, string value, string language, Action<string> set)
    {
        var entry = Ui.PageLabel(new TextBox { Header = header, Text = value, FlowDirection = Direction(language) }, _l.IsRtl);
        entry.TextChanged += (_, _) =>
        {
            set(entry.Text);
            _vm.Changed();
        };
        return entry;
    }

    private void RenderPreview()
    {
        _preview.Children.Clear();
        var rows = _vm.Preview;
        if (rows.Count == 0)
        {
            Ui.Status(_summary, null);
            return;
        }

        var s = BulkRename.Summary(rows);
        Ui.Status(_summary, _l.Format("studio.bulk.rename.summary", s.Applies, s.Skipped, s.Blocked, s.Duplicates, s.Unchanged));
        var order = _vm.Order;
        for (var i = 0; i < order.Count; i++)
        {
            var id = order[i];
            var mine = rows.Where(r => r.Id == id).ToList();
            var line = new Grid { ColumnSpacing = 8 };
            foreach (var w in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) line.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var title = _vm.TitleOf(id, _l.Language);
            var include = new CheckBox { IsChecked = !_vm.Rename.Excluded.Contains(id), MinWidth = 0 };
            AutomationProperties.SetName(include, _l.Format("studio.bulk.rename.include", title));
            include.Click += (_, _) =>
            {
                if (include.IsChecked == true) _vm.Rename.Excluded.Remove(id);
                else _vm.Rename.Excluded.Add(id);
                _vm.Changed();
            };
            line.Children.Add(include);
            var position = Ui.Text(_l.Format("studio.bulk.rename.position", i + 1), dim: true);
            position.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(position, 1);
            line.Children.Add(position);
            var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            foreach (var row in mine)
            {
                var after = row.Excluded ? _l["studio.bulk.rename.excluded"]
                    : row.SkippedNoTitle ? _l["studio.bulk.rename.skippedNoTitle." + row.Language]
                    : !row.Changed ? _l["studio.bulk.rename.unchanged"]
                    : row.After;
                var problems = row.Problems.Select(p => p switch
                {
                    BulkRename.Problem.Empty => _l["studio.bulk.rename.problemEmpty"],
                    BulkRename.Problem.TooLong => _l.Plural("studio.bulk.rename.problemTooLong", VideoTitle.Max),
                    _ => _l["studio.bulk.rename.problemDuplicate"],
                });
                var label = Ui.Text((row.Before.Length > 0 ? row.Before : _l["studio.bulk.rename.emptyValue"]) + "  →  " + after);
                Ui.Clamp(label, 3);
                label.FlowDirection = Direction(row.Language);
                texts.Children.Add(label);
                // On a line of its own: a long title's ellipsis never hides it
                var problem = Ui.Text("");
                Ui.Status(problem, _l.Join(problems.ToArray()));
                if (row.Blocked)
                {
                    label.Foreground = LanternGlass.Res("StudioDangerBrush");
                    problem.Foreground = LanternGlass.Res("StudioDangerBrush");
                }

                texts.Children.Add(problem);
            }

            Grid.SetColumn(texts, 2);
            line.Children.Add(texts);
            var up = Ui.Button("↑", () => _vm.Move(id, -1), name: _l.Format("studio.bulk.rename.moveUp", title));
            up.IsEnabled = i > 0;
            Grid.SetColumn(up, 3);
            var down = Ui.Button("↓", () => _vm.Move(id, 1), name: _l.Format("studio.bulk.rename.moveDown", title));
            down.IsEnabled = i < order.Count - 1;
            Grid.SetColumn(down, 4);
            line.Children.Add(up);
            line.Children.Add(down);
            _preview.Children.Add(line);
        }
    }

    private void PlaylistContent(StackPanel box)
    {
        var add = new StackPanel { Spacing = 4 };
        var remove = new StackPanel { Spacing = 4 };
        void Fill(StudioPlaylist p)
        {
            var a = new CheckBox { Content = p.TitleFor(_l.Language), IsChecked = _vm.PlaylistsAdd.Contains(p.Id) };
            a.Click += (_, _) =>
            {
                if (a.IsChecked == true) _vm.PlaylistsAdd.Add(p.Id);
                else _vm.PlaylistsAdd.Remove(p.Id);
                _vm.Changed();
            };
            add.Children.Add(a);
            var r = new CheckBox { Content = p.TitleFor(_l.Language) };
            r.Click += (_, _) =>
            {
                if (r.IsChecked == true) _vm.PlaylistsRemove.Add(p.Id);
                else _vm.PlaylistsRemove.Remove(p.Id);
                _vm.Changed();
            };
            remove.Children.Add(r);
        }

        foreach (var p in _playlists) Fill(p);
        box.Children.Add(Ui.Heading(_l["studio.bulk.fields.addToPlaylists"]));
        box.Children.Add(add);
        var create = new Grid { ColumnSpacing = 8 };
        create.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        create.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBox { PlaceholderText = _l["studio.bulk.newPlaylist"] };
        AutomationProperties.SetName(name, _l["studio.bulk.newPlaylist"]);
        create.Children.Add(name);
        var make = Ui.Button(_l["studio.bulk.create"], async () =>
        {
            if (await _createPlaylist(name.Text) is { } made)
            {
                _vm.PlaylistsAdd.Add(made.Id);
                Fill(made);
                name.Text = "";
                _vm.Changed();
            }
        });
        Grid.SetColumn(make, 1);
        create.Children.Add(make);
        box.Children.Add(create);
        box.Children.Add(Ui.Heading(_l["studio.bulk.fields.removeFromPlaylists"]));
        box.Children.Add(remove);
    }

    // ---- Confirm and result --------------------------------------------------------------------------------------------

    private void RenderConfirm()
    {
        var ready = _vm.Ready;
        _body.Children.Add(Ui.Heading(_l.Format("studio.bulk.confirmTitle", _vm.ConfirmCount)));
        _body.Children.Add(Ui.Text(_l.Format("studio.bulk.confirmBody", _l.Join(ready.Select(FieldName).ToArray())), dim: true));
        foreach (var f in BulkEditViewModel.Fields)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Ui.Text(FieldName(f)));
            var state = Ui.Text(ready.Contains(f) ? _l["studio.bulk.willChange"] : _l["studio.bulk.untouched"], dim: !ready.Contains(f));
            if (ready.Contains(f)) state.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            Grid.SetColumn(state, 1);
            row.Children.Add(state);
            _body.Children.Add(row);
        }

    }

    private void RenderResult()
    {
        _body.Children.Add(Ui.Heading(_l["studio.bulk.resultTitle"]));
        _body.Children.Add(Ui.Text(_vm.Failed > 0 ? _l.Format("studio.bulk.partial", _vm.Succeeded, _vm.Failed) : _l.Format("studio.bulk.done", _vm.Succeeded)));
        if (_vm.Cancelled) _body.Children.Add(Ui.Text(_l.Format("studio.bulk.cancelled", _vm.Done, _vm.Total), dim: true));
        if (_vm.FailedOutcomes.Count > 0)
        {
            var reasons = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (code, count) in _vm.Reasons)
            {
                reasons.Children.Add(new Border
                {
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(10, 2, 10, 2),
                    CornerRadius = new CornerRadius(10),
                    BorderThickness = new Thickness(1),
                    BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
                    Child = new TextBlock { Text = _l.Format("studio.videos.statusCount", Reason(code), count) },
                });
            }

            _body.Children.Add(Sideways(reasons));
            var list = new StackPanel { Spacing = 4 };
            foreach (var o in _vm.FailedOutcomes)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(Ui.Clamp(Ui.Text(_vm.TitleOf(o.VideoId, _l.Language))));
                var why = new TextBlock { Text = o.Code == VideoTitle.TooLongCode ? VideoTitleText.TooLong(_l) : Reason(o.Code ?? "failed"), TextWrapping = TextWrapping.Wrap, MaxWidth = 280, Foreground = LanternGlass.Res("StudioDangerBrush") };
                Grid.SetColumn(why, 1);
                row.Children.Add(why);
                list.Children.Add(row);
            }

            _body.Children.Add(new Expander { Header = _l["studio.bulk.failedList"], Content = list, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }

        if (_vm.TermsRequired) _body.Children.Add(new TextBlock { Text = _l["studio.terms.required"], TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush") });

        var actions = Ui.Row();
        if (_vm.RetryCount > 0) actions.Children.Add(Ui.Button(_l.Format("studio.bulk.retryFailed", _vm.RetryCount), () => _vm.RetryFailedAsync()));
        if (_vm.CanUndo)
        {
            var undo = Ui.Button(_vm.Undoing ? _l["studio.bulk.undoing"] : _l["studio.bulk.undo"], () => _vm.UndoAsync());
            undo.IsEnabled = !_vm.Undoing;
            actions.Children.Add(undo);
        }

        _body.Children.Add(actions);
        if (_vm.CanUndo) _body.Children.Add(Ui.Text(_l["studio.bulk.undoHint"], dim: true));
        if (_vm.Undone is { } u)
        {
            _body.Children.Add(Ui.Text(u.Kept > 0 ? _l.Format("studio.bulk.undoPartial", u.Restored, u.Kept) : _l.Format("studio.bulk.undone", u.Restored)));
        }

        Buttons(_l["studio.bulk.close"], "", "", !_vm.Undoing);
    }

    private static ScrollViewer Sideways(UIElement content) => new()
    {
        Content = content,
        HorizontalScrollMode = ScrollMode.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    private string Reason(string code)
    {
        var key = "studio.bulk.reasons." + code;
        var text = _l[key];
        return text == key ? _l["studio.bulk.reasons.failed"] : text;
    }
}
