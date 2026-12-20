using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Web Studio's "Edit selected" panel as a libadwaita dialog: tick fields (live rename preview), review, run with
/// progress and Stop, then the result with retry and a 24-hour Undo. Closing is blocked while a run or an undo is
/// in flight.
/// </summary>
internal sealed class BulkEditDialog
{
    private readonly Localizer _l;
    private readonly BulkEditViewModel _vm;
    private readonly IReadOnlyList<StudioPlaylist> _playlists;
    private readonly Func<string, Task<StudioPlaylist?>> _createPlaylist;
    private readonly Adw.Dialog _dialog = Adw.Dialog.New();
    private readonly Gtk.Box _body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Box _footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Box _preview = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.Label _summary = Ui.Label("", dim: true);
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Button _review;
    private Gtk.Widget? _form;
    private readonly bool _rtl;

    public BulkEditDialog(Localizer l, BulkEditViewModel vm, IReadOnlyList<StudioPlaylist> playlists, Func<string, Task<StudioPlaylist?>> createPlaylist)
    {
        _l = l;
        _vm = vm;
        _playlists = playlists.ToList();
        _createPlaylist = createPlaylist;
        _rtl = l.IsRtl;
        _dialog.SetTitle(l.Format("studio.bulk.panelTitle", vm.Count));
        _dialog.SetContentWidth(720);
        _dialog.SetContentHeight(720);
        var header = Adw.HeaderBar.New();
        var view = Adw.ToolbarView.New();
        view.AddTopBar(header);
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetVexpand(true);
        _body.SetMarginStart(20);
        _body.SetMarginEnd(20);
        _body.SetMarginTop(12);
        _body.SetMarginBottom(12);
        scroll.SetChild(_body);
        view.SetContent(scroll);
        _footer.SetHalign(Gtk.Align.End);
        _footer.SetMarginStart(20);
        _footer.SetMarginEnd(20);
        _footer.SetMarginTop(8);
        _footer.SetMarginBottom(12);
        view.AddBottomBar(_footer);
        _dialog.SetChild(view);
        _error.AddCssClass("error");
        _review = Ui.Button(l["studio.bulk.review"], () => _vm.ReviewChanges(), "suggested-action");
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
                case nameof(BulkEditViewModel.CanReview): _review.SetSensitive(_vm.CanReview); break;
                case nameof(BulkEditViewModel.ErrorKey): Ui.Status(_error, _vm.ErrorKey is { } k ? _l[k] : null); break;
            }
        };
        _dialog.OnCloseAttempt += (_, _) =>
        {
            if (_vm.Step != BulkStep.Running && !_vm.Undoing) _dialog.ForceClose();
        };
        _dialog.SetCanClose(false);
        Render();
    }

    public event EventHandler? Closed;

    public void Present(Gtk.Widget parent)
    {
        _dialog.OnClosed += (_, _) => Closed?.Invoke(this, EventArgs.Empty);
        _dialog.Present(parent);
    }

    private void Render()
    {
        Ui.Clear(_body);
        Ui.Clear(_footer);
        switch (_vm.Step)
        {
            case BulkStep.Form:
                _body.Append(Ui.Label(_l["studio.bulk.panelIntro"], dim: true));
                _form ??= BuildForm();
                _body.Append(_form);
                _body.Append(_error);
                _footer.Append(Ui.Button(_l["studio.bulk.cancel"], () => _dialog.ForceClose()));
                _review.SetSensitive(_vm.CanReview);
                _footer.Append(_review);
                break;
            case BulkStep.Confirm:
                RenderConfirm();
                break;
            case BulkStep.Running:
            {
                var text = _l.Format("studio.bulk.progress", _vm.Done, _vm.Total);
                _body.Append(Ui.Label(text));
                var bar = Gtk.ProgressBar.New();
                bar.SetFraction(_vm.Total == 0 ? 0 : _vm.Done / (double)_vm.Total);
                Ui.Say(bar, text);
                _body.Append(bar);
                _footer.Append(Ui.Button(_l["studio.bulk.cancelRun"], _vm.Stop));
                break;
            }

            case BulkStep.Result:
                RenderResult();
                break;
        }
    }

    // ---- Form ----------------------------------------------------------------------------------------------------------

    private Gtk.Widget BuildForm()
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        foreach (var field in BulkEditViewModel.Fields)
        {
            var name = FieldName(field);
            var tick = Gtk.CheckButton.NewWithLabel(_l.Format("studio.bulk.changeField", name));
            var content = FieldContent(field);
            content.SetMarginStart(28);
            content.SetVisible(false);
            tick.OnToggled += (_, _) =>
            {
                content.SetVisible(tick.GetActive());
                _vm.Tick(field, tick.GetActive());
            };
            var card = Ui.Card(6);
            card.Append(tick);
            card.Append(content);
            box.Append(card);
        }

        return box;
    }

    private string FieldName(BulkField f) => _l["studio.bulk.fields." + f.ToString().ToLowerInvariant()];

    private Gtk.Box FieldContent(BulkField f)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        switch (f)
        {
            case BulkField.Title: TitleContent(box); break;
            case BulkField.Description:
                foreach (var language in BulkRename.Languages)
                {
                    var state = _vm.Description[language];
                    var on = Gtk.CheckButton.NewWithLabel(_l["studio.bulk.fields.description" + (language == "ar" ? "Ar" : "En")]);
                    on.SetActive(state.Enabled);
                    var mode = Choice(BulkEditViewModel.DescriptionModes.Select(m => _l["studio.bulk.fields." + m]).ToArray(),
                        BulkEditViewModel.DescriptionModes.ToList().IndexOf(state.Mode), i => state.Mode = BulkEditViewModel.DescriptionModes[i]);
                    var text = Gtk.TextView.New();
                    text.SetWrapMode(Gtk.WrapMode.WordChar);
                    text.SetSizeRequest(-1, 80);
                    Ui.SetTextDirection(text, language == "ar");
                    text.GetBuffer().OnChanged += (_, _) =>
                    {
                        var buffer = text.GetBuffer();
                        buffer.GetBounds(out var s, out var e);
                        state.Text = buffer.GetText(s, e, false);
                        _vm.Changed();
                    };
                    var frame = Gtk.Frame.New(null);
                    frame.SetChild(text);
                    var inner = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
                    inner.Append(Ui.LabelledAbove(_l["studio.bulk.fields.descriptionMode"], mode));
                    inner.Append(frame);
                    inner.SetVisible(state.Enabled);
                    on.OnToggled += (_, _) =>
                    {
                        state.Enabled = on.GetActive();
                        inner.SetVisible(state.Enabled);
                        _vm.Changed();
                    };
                    box.Append(on);
                    box.Append(inner);
                }

                break;
            case BulkField.Category:
            {
                var categories = StudioCatalog.Categories.ToList();
                box.Append(Choice(categories.Select(c => _l["studio.category." + c]).Prepend(_l["studio.bulk.fields.categoryPlaceholder"]).ToArray(), 0,
                    i => _vm.Category = i == 0 ? "" : categories[i - 1]));
                break;
            }

            case BulkField.Language:
            {
                var languages = StudioCatalog.Languages.ToList();
                box.Append(Choice(languages.Select(c => _l["studio.language." + c]).ToArray(), Math.Max(0, languages.IndexOf(_vm.Language)), i => _vm.Language = languages[i]));
                break;
            }

            case BulkField.Visibility:
                box.Append(Choice(BulkEditViewModel.Visibilities.Select(v => _l["studio.bulk.fields." + v]).ToArray(), 2, i => _vm.Visibility = BulkEditViewModel.Visibilities[i]));
                break;
            case BulkField.Playlists: PlaylistContent(box); break;
            case BulkField.Tags:
            {
                box.Append(Ui.LabelledAbove(_l["studio.bulk.fields.tagsMode"], Choice(new[] { _l["studio.bulk.fields.tagsAdd"], _l["studio.bulk.fields.tagsRemove"], _l["studio.bulk.fields.tagsReplace"] }, 0,
                    i => _vm.TagsMode = BulkEditViewModel.TagModes[i])));
                var tags = Gtk.Entry.New();
                tags.SetPlaceholderText(_l["studio.upload.tags"]);
                tags.OnChanged += (_, _) =>
                {
                    _vm.Tags = tags.GetText();
                    _vm.Changed();
                };
                box.Append(tags);
                break;
            }

            case BulkField.Comments:
                box.Append(Choice(new[] { _l["studio.bulk.fields.commentsOn"], _l["studio.bulk.fields.commentsHeld"], _l["studio.bulk.fields.commentsOff"] }, 0,
                    i => _vm.Comments = BulkEditViewModel.CommentModes[i]));
                break;
        }

        return box;
    }

    private Gtk.DropDown Choice(string[] options, int selected, Action<int> chosen)
    {
        var drop = Gtk.DropDown.NewFromStrings(options);
        drop.SetSelected((uint)Math.Max(0, selected));
        drop.OnNotify += (sender, e) =>
        {
            if (e.Pspec.GetName() != "selected") return;
            chosen((int)drop.GetSelected());
            _vm.Changed();
        };
        return drop;
    }

    private void TitleContent(Gtk.Box box)
    {
        var r = _vm.Rename;
        box.Append(Ui.Label(_l["studio.bulk.rename.languages"]));
        box.Append(Ui.Label(_l["studio.bulk.rename.languagesHint"], dim: true));
        foreach (var language in BulkRename.Languages)
        {
            var on = Gtk.CheckButton.NewWithLabel(_l["studio.bulk.rename.lang" + (language == "ar" ? "Ar" : "En")]);
            on.SetActive(r.Languages.Contains(language));
            var rule = RuleContent(language);
            rule.SetMarginStart(28);
            rule.SetVisible(on.GetActive());
            on.OnToggled += (_, _) =>
            {
                if (on.GetActive() && !r.Languages.Contains(language)) r.Languages.Add(language);
                if (!on.GetActive()) r.Languages.Remove(language);
                r.Languages.Sort(StringComparer.Ordinal);
                rule.SetVisible(on.GetActive());
                _vm.Changed();
            };
            box.Append(on);
            box.Append(rule);
        }

        // Numbering both languages share
        box.Append(Ui.Heading(_l["studio.bulk.numberingShared"]));
        var numbers = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        numbers.Append(Ui.LabelledAbove(_l["studio.bulk.rename.start"], Spin(-9999, 99999, r.Start, v => r.Start = v)));
        numbers.Append(Ui.LabelledAbove(_l["studio.bulk.rename.step"], Spin(-999, 999, r.Step, v => r.Step = v)));
        numbers.Append(Ui.LabelledAbove(_l["studio.bulk.rename.pad"], Spin(1, 9, r.Pad, v => r.Pad = v)));
        box.Append(numbers);
        box.Append(Ui.LabelledAbove(_l["studio.bulk.rename.arabicDigits"], Choice(new[] { _l.Format("studio.bulk.rename.digitsLatin", "1", "2", "3"), _l["studio.bulk.rename.digitsArabic"] },
            r.ArabicIndicDigits ? 1 : 0, i => r.ArabicIndicDigits = i == 1)));

        box.Append(Ui.Heading(_l["studio.bulk.rename.preview"]));
        box.Append(Ui.Label(_l["studio.bulk.rename.previewCaption"], dim: true));
        box.Append(_summary);
        box.Append(_preview);
        RenderPreview();
    }

    private Gtk.SpinButton Spin(int min, int max, int value, Action<int> set)
    {
        var spin = Gtk.SpinButton.NewWithRange(min, max, 1);
        spin.SetValue(value);
        spin.OnValueChanged += (_, _) =>
        {
            set(spin.GetValueAsInt());
            _vm.Changed();
        };
        return spin;
    }

    private Gtk.Box RuleContent(string language)
    {
        var rule = _vm.Rename.Rules[language];
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var pattern = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var replace = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var affix = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var casing = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var panes = new[] { pattern, replace, affix, casing };
        void Show()
        {
            for (var i = 0; i < panes.Length; i++) panes[i].SetVisible((int)rule.Mode == i);
        }

        box.Append(Ui.LabelledAbove(_l["studio.bulk.rename.modeLabel"], Choice(new[] { _l["studio.bulk.rename.modePattern"], _l["studio.bulk.rename.modeReplace"], _l["studio.bulk.rename.modeAffix"], _l["studio.bulk.rename.modeCase"] },
            (int)rule.Mode, i =>
            {
                rule.Mode = (BulkRename.Mode)i;
                Show();
            })));

        var patternEntry = TextEntry(rule.Pattern, language, v => rule.Pattern = v);
        pattern.Append(Ui.LabelledAbove(_l["studio.bulk.rename.pattern"], patternEntry));
        var tokens = Gtk.FlowBox.New();
        tokens.SetSelectionMode(Gtk.SelectionMode.None);
        foreach (var (token, key) in new[] { ("{n}", "tokenN"), ("{title}", "tokenTitle"), ("{filename}", "tokenFilename"), ("{date}", "tokenDate"), ("{channel}", "tokenChannel") })
        {
            var b = Ui.Button(_l["studio.bulk.rename." + key], () =>
            {
                var at = patternEntry.GetPosition();
                patternEntry.InsertText(token, token.Length, ref at);
                patternEntry.SetPosition(at);
            }, "flat");
            Ui.Named(b, _l.Format("studio.bulk.rename.insertToken", token));
            tokens.Append(b);
        }

        pattern.Append(tokens);
        pattern.Append(Ui.Label(_l["studio.bulk.rename.patternHint"], dim: true));
        replace.Append(Ui.LabelledAbove(_l["studio.bulk.rename.find"], TextEntry(rule.Find, language, v => rule.Find = v)));
        replace.Append(Ui.LabelledAbove(_l["studio.bulk.rename.replaceWith"], TextEntry(rule.Replace, language, v => rule.Replace = v)));
        var ignore = Gtk.CheckButton.NewWithLabel(_l["studio.bulk.rename.ignoreCase"]);
        ignore.OnToggled += (_, _) =>
        {
            rule.IgnoreCase = ignore.GetActive();
            _vm.Changed();
        };
        replace.Append(ignore);
        affix.Append(Ui.LabelledAbove(_l["studio.bulk.rename.prefix"], TextEntry(rule.Prefix, language, v => rule.Prefix = v)));
        affix.Append(Ui.LabelledAbove(_l["studio.bulk.rename.suffix"], TextEntry(rule.Suffix, language, v => rule.Suffix = v)));
        casing.Append(Ui.LabelledAbove(_l["studio.bulk.rename.caseMode"], Choice(new[] { _l["studio.bulk.rename.caseUpper"], _l["studio.bulk.rename.caseLower"], _l["studio.bulk.rename.caseTitle"], _l["studio.bulk.rename.caseSentence"] },
            (int)rule.Case, i => rule.Case = (BulkRename.CaseMode)i)));
        foreach (var pane in panes) box.Append(pane);
        Show();
        return box;
    }

    private Gtk.Entry TextEntry(string value, string language, Action<string> set)
    {
        var entry = Gtk.Entry.New();
        entry.SetText(value);
        Ui.SetTextDirection(entry, language == "ar");
        entry.OnChanged += (_, _) =>
        {
            set(entry.GetText());
            _vm.Changed();
        };
        return entry;
    }

    private void RenderPreview()
    {
        Ui.Clear(_preview);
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
            var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var include = Gtk.CheckButton.New();
            include.SetActive(!_vm.Rename.Excluded.Contains(id));
            var title = _vm.TitleOf(id, _l.Language);
            Ui.Named(include, _l.Format("studio.bulk.rename.include", title));
            include.OnToggled += (_, _) =>
            {
                if (include.GetActive()) _vm.Rename.Excluded.Remove(id);
                else _vm.Rename.Excluded.Add(id);
                _vm.Changed();
            };
            line.Append(include);
            line.Append(Ui.Label(_l.Format("studio.bulk.rename.position", i + 1), dim: true));
            var texts = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            texts.SetHexpand(true);
            foreach (var row in mine)
            {
                var after = row.Excluded ? _l["studio.bulk.rename.excluded"]
                    : row.SkippedNoTitle ? _l["studio.bulk.rename.skippedNoTitle." + row.Language]
                    : !row.Changed ? _l["studio.bulk.rename.unchanged"]
                    : row.After;
                var problems = row.Problems.Select(p => p switch
                {
                    BulkRename.Problem.Empty => _l["studio.bulk.rename.problemEmpty"],
                    BulkRename.Problem.TooLong => _l.Format("studio.bulk.rename.problemTooLong", VideoTitleText.Cap(_l)),
                    _ => _l["studio.bulk.rename.problemDuplicate"],
                });
                var label = Ui.Label((row.Before.Length > 0 ? row.Before : _l["studio.bulk.rename.emptyValue"]) + "  →  " + after);
                Ui.Clamp(label, 3);
                Ui.SetTextDirection(label, row.Language == "ar");
                texts.Append(label);
                // On a line of its own: a long title's ellipsis never hides it
                var problem = Ui.Label(_l.Join(problems.ToArray()));
                problem.SetVisible(row.Problems.Count > 0);
                if (row.Blocked)
                {
                    label.AddCssClass("error");
                    problem.AddCssClass("error");
                }

                texts.Append(problem);
            }

            line.Append(texts);
            var up = Ui.Button("↑", () => _vm.Move(id, -1), "flat");
            Ui.Named(up, _l.Format("studio.bulk.rename.moveUp", title));
            up.SetSensitive(i > 0);
            var down = Ui.Button("↓", () => _vm.Move(id, 1), "flat");
            Ui.Named(down, _l.Format("studio.bulk.rename.moveDown", title));
            down.SetSensitive(i < order.Count - 1);
            line.Append(up);
            line.Append(down);
            _preview.Append(line);
        }
    }

    private void PlaylistContent(Gtk.Box box)
    {
        var add = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var remove = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        void Fill(StudioPlaylist p)
        {
            var a = Gtk.CheckButton.NewWithLabel(p.TitleFor(_l.Language));
            a.SetActive(_vm.PlaylistsAdd.Contains(p.Id));
            a.OnToggled += (_, _) =>
            {
                if (a.GetActive()) _vm.PlaylistsAdd.Add(p.Id);
                else _vm.PlaylistsAdd.Remove(p.Id);
                _vm.Changed();
            };
            add.Append(a);
            var r = Gtk.CheckButton.NewWithLabel(p.TitleFor(_l.Language));
            r.OnToggled += (_, _) =>
            {
                if (r.GetActive()) _vm.PlaylistsRemove.Add(p.Id);
                else _vm.PlaylistsRemove.Remove(p.Id);
                _vm.Changed();
            };
            remove.Append(r);
        }

        foreach (var p in _playlists) Fill(p);
        box.Append(Ui.Heading(_l["studio.bulk.fields.addToPlaylists"]));
        box.Append(add);
        var create = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var name = Gtk.Entry.New();
        name.SetPlaceholderText(_l["studio.bulk.newPlaylist"]);
        name.SetHexpand(true);
        create.Append(name);
        create.Append(Ui.Button(_l["studio.bulk.create"], async () =>
        {
            if (await _createPlaylist(name.GetText()) is { } made)
            {
                _vm.PlaylistsAdd.Add(made.Id);
                Fill(made);
                name.SetText("");
                _vm.Changed();
            }
        }));
        box.Append(create);
        box.Append(Ui.Heading(_l["studio.bulk.fields.removeFromPlaylists"]));
        box.Append(remove);
    }

    // ---- Confirm and result --------------------------------------------------------------------------------------------

    private void RenderConfirm()
    {
        var ready = _vm.Ready;
        var heading = Ui.Heading(_l.Format("studio.bulk.confirmTitle", _vm.ConfirmCount));
        _body.Append(heading);
        _body.Append(Ui.Label(_l.Format("studio.bulk.confirmBody", _l.Join(ready.Select(FieldName).ToArray())), dim: true));
        foreach (var f in BulkEditViewModel.Fields)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var name = Ui.Label(FieldName(f));
            name.SetHexpand(true);
            row.Append(name);
            var state = Ui.Label(ready.Contains(f) ? _l["studio.bulk.willChange"] : _l["studio.bulk.untouched"], dim: !ready.Contains(f));
            if (ready.Contains(f)) state.AddCssClass("heading");
            row.Append(state);
            _body.Append(row);
        }

        _footer.Append(Ui.Button(_l["studio.bulk.back"], _vm.Back));
        _footer.Append(Ui.Button(_l["studio.bulk.confirmApply"], () => _ = _vm.ApplyAsync(), "suggested-action"));
    }

    private void RenderResult()
    {
        _body.Append(Ui.Heading(_l["studio.bulk.resultTitle"]));
        _body.Append(Ui.Label(_vm.Failed > 0 ? _l.Format("studio.bulk.partial", _vm.Succeeded, _vm.Failed) : _l.Format("studio.bulk.done", _vm.Succeeded)));
        if (_vm.Cancelled) _body.Append(Ui.Label(_l.Format("studio.bulk.cancelled", _vm.Done, _vm.Total), dim: true));
        if (_vm.FailedOutcomes.Count > 0)
        {
            var reasons = Gtk.FlowBox.New();
            reasons.SetSelectionMode(Gtk.SelectionMode.None);
            foreach (var (code, count) in _vm.Reasons)
            {
                var chip = Gtk.Label.New(_l.Format("studio.videos.statusCount", Reason(code), count));
                chip.AddCssClass("pill-tag");
                reasons.Append(chip);
            }

            _body.Append(reasons);
            var list = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
            foreach (var o in _vm.FailedOutcomes)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var title = Ui.VideoTitle(_vm.TitleOf(o.VideoId, _l.Language));
                title.SetHexpand(true);
                row.Append(title);
                var why = Ui.Label(o.Code == VideoTitle.TooLongCode ? VideoTitleText.TooLong(_l) : Reason(o.Code ?? "failed"));
                why.SetMaxWidthChars(36);
                why.AddCssClass("error");
                row.Append(why);
                list.Append(row);
            }

            // A toggle, not an expander: its arrow would not follow a right-to-left page
            var toggle = Gtk.ToggleButton.NewWithLabel(_l["studio.bulk.failedList"]);
            toggle.SetHalign(Gtk.Align.Start);
            list.SetVisible(false);
            toggle.OnToggled += (_, _) => list.SetVisible(toggle.GetActive());
            _body.Append(toggle);
            _body.Append(list);
        }

        if (_vm.TermsRequired)
        {
            var terms = Ui.Label(_l["studio.terms.required"]);
            terms.AddCssClass("error");
            _body.Append(terms);
        }

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        if (_vm.RetryCount > 0) actions.Append(Ui.Button(_l.Format("studio.bulk.retryFailed", _vm.RetryCount), () => _ = _vm.RetryFailedAsync()));
        if (_vm.CanUndo)
        {
            var undo = Ui.Button(_vm.Undoing ? _l["studio.bulk.undoing"] : _l["studio.bulk.undo"], () => _ = _vm.UndoAsync());
            undo.SetSensitive(!_vm.Undoing);
            actions.Append(undo);
        }

        _body.Append(actions);
        if (_vm.CanUndo) _body.Append(Ui.Label(_l["studio.bulk.undoHint"], dim: true));
        if (_vm.Undone is { } u)
        {
            _body.Append(Ui.Label(u.Kept > 0 ? _l.Format("studio.bulk.undoPartial", u.Restored, u.Kept) : _l.Format("studio.bulk.undone", u.Restored)));
        }

        _footer.Append(Ui.Button(_l["studio.bulk.close"], () => _dialog.ForceClose(), "suggested-action"));
    }

    private string Reason(string code)
    {
        var key = "studio.bulk.reasons." + code;
        var text = _l[key];
        return text == key ? _l["studio.bulk.reasons.failed"] : text;
    }
}
