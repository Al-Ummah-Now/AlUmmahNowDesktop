using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Settings;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Settings → General (web GeneralTab): Ownership with Move channel, Upload limits, Upload defaults (the account's
/// templates and their editor) and the owner's Delete channel. Rebuilt in parts, coalesced on the GLib idle loop; typing
/// never rebuilds the field being typed in.
/// </summary>
public sealed class StudioGeneralPage
{
    [Flags]
    private enum Part
    {
        None = 0,
        Ownership = 1,
        Move = 2,
        Receivers = 4,
        Limits = 8,
        Templates = 16,
        Editor = 32,
        Danger = 64,
        Notice = 128,
        All = 255,
    }

    private readonly Localizer _l;
    private readonly GeneralViewModel _vm;
    private readonly UploadDefaultsViewModel _uploads;
    private readonly Action _openPermissions;
    private readonly Gtk.ScrolledWindow _scroll = Gtk.ScrolledWindow.New();
    private readonly Gtk.Box _page;
    // The page's cards, or (while a template is edited) the template's form alone, so its Save ends what is on screen
    private readonly Gtk.Box _settings = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Gtk.Label _notice = Ui.Label("");
    private readonly Dictionary<string, Gtk.Box> _cards = new(StringComparer.Ordinal);
    private readonly Gtk.Box _ownership = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Box _moveCard = Ui.Card(12);
    private readonly Gtk.Box _receivers = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Box _limits = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Box _uploadsCard = Ui.Card(12);
    private readonly Gtk.Box _templates = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Box _editor = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Box _danger = Ui.Card(12);
    private Gtk.Button? _send;
    private Gtk.Button? _confirmDelete;
    private Gtk.Label? _deleteFailed;
    private Gtk.Label? _editorError;
    private Gtk.Button? _editorSave;
    private Gtk.Widget? _insertInto;
    private Part _pending;
    private bool _syncing;

    public StudioGeneralPage(Localizer l, GeneralViewModel vm, Gtk.Window window, Action openPermissions, CollaborationsView? collaborations = null)
    {
        _l = l;
        _vm = vm;
        _uploads = vm.UploadDefaults;
        _openPermissions = openPermissions;
        _vm.Confirm = ConfirmKeys.For(window, l);
        _vm.Language = () => l.Language;
        _uploads.Confirm = ConfirmKeys.For(window, l);
        _uploads.Language = () => l.Language;

        _page = Ui.Page(16);
        _scroll.SetChild(_page);
        _scroll.SetVexpand(true);
        _scroll.SetHexpand(true);
        Root = _scroll;

        _page.Append(Ui.Heading(l["studio.general.heading"]));
        _page.Append(_notice);
        _notice.SetVisible(false);
        _page.Append(_settings);
        _page.Append(_editor);

        var ownership = Ui.Card(12);
        ownership.Append(Ui.CardTitle(l["studio.general.ownership"]));
        ownership.Append(_ownership);
        _settings.Append(ownership);
        _cards["ownership"] = ownership;

        _settings.Append(_moveCard);
        _cards["move"] = _moveCard;

        var limits = Ui.Card(12);
        limits.Append(Ui.CardTitle(l["studio.general.limits"]));
        limits.Append(_limits);
        _settings.Append(limits);
        _cards["limits"] = limits;

        if (collaborations != null)
        {
            var card = CollaborationSettingsDialog.Card(l, () => _ = collaborations.OpenSettingsAsync());
            card.SetVisible(collaborations.Vm.ShowsSettings);
            collaborations.Vm.PropertyChanged += (_, _) => card.SetVisible(collaborations.Vm.ShowsSettings);
            _settings.Append(card);
            _cards["collaborations"] = card;
        }

        _uploadsCard.Append(Ui.CardTitle(l["studio.general.uploadDefaults"]));
        _uploadsCard.Append(Ui.Label(l["studio.general.uploadDefaultsBody"], dim: true));
        _uploadsCard.Append(Ui.Label(l["studio.uploadDefaults.body"], dim: true));
        var create = Ui.Button(l["studio.uploadDefaults.create"], _uploads.New, "suggested-action");
        create.SetHalign(Gtk.Align.Start);
        _uploadsCard.Append(create);
        _uploadsCard.Append(_templates);
        _settings.Append(_uploadsCard);
        _cards["uploadDefaults"] = _uploadsCard;

        _danger.AddCssClass("danger-card");
        _settings.Append(_danger);
        _cards["danger"] = _danger;

        _vm.PropertyChanged += OnChanged;
        _uploads.PropertyChanged += OnUploadsChanged;
        Render(Part.All);
    }

    public Gtk.Widget Root { get; }

    /// <summary>Nothing is loading or waiting to be drawn, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && !_vm.MoveLoading && _vm.MoveBusy == null && !_uploads.IsLoading && !_uploads.Saving && _pending == Part.None;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GeneralViewModel.MoveTyped):
            case nameof(GeneralViewModel.CanSendOffer):
                _send?.SetSensitive(_vm.CanSendOffer);
                return;
            case nameof(GeneralViewModel.DeleteTyped):
            case nameof(GeneralViewModel.CanConfirmDelete):
            case nameof(GeneralViewModel.DeleteConfirmed):
                _confirmDelete?.SetSensitive(_vm.CanConfirmDelete);
                return;
            case nameof(GeneralViewModel.DeleteFailed):
                // Typing again hides the error in place: rebuilding the card would take the focus from the field
                _deleteFailed?.SetVisible(_vm.DeleteFailed);
                return;
        }

        Queue(e.PropertyName switch
        {
            nameof(GeneralViewModel.IsOwner) or nameof(GeneralViewModel.CanMove) or nameof(GeneralViewModel.CanSeeTeam) or nameof(GeneralViewModel.OwnerName) => Part.Ownership | Part.Move | Part.Limits,
            nameof(GeneralViewModel.Limits) or nameof(GeneralViewModel.LimitsFailed) or nameof(GeneralViewModel.IsLoading) => Part.Limits,
            nameof(GeneralViewModel.MoveOpen) or nameof(GeneralViewModel.Move) or nameof(GeneralViewModel.MoveLoading) or nameof(GeneralViewModel.MoveLoadErrorKey)
                or nameof(GeneralViewModel.MoveNotYours) or nameof(GeneralViewModel.Receiver) or nameof(GeneralViewModel.MoveNotice)
                or nameof(GeneralViewModel.MoveBusy) => Part.Move | Part.Ownership,
            nameof(GeneralViewModel.Receivers) or nameof(GeneralViewModel.ReceiversLoaded) or nameof(GeneralViewModel.NoAdmins) => Part.Receivers,
            nameof(GeneralViewModel.DeleteOpen) or nameof(GeneralViewModel.Deleting) or nameof(GeneralViewModel.CanDelete)
                or nameof(GeneralViewModel.OtherChannels) or nameof(GeneralViewModel.DeleteName) or nameof(GeneralViewModel.NewMainId) => Part.Danger,
            nameof(GeneralViewModel.Notice) => Part.Notice,
            nameof(GeneralViewModel.IsAvailable) or nameof(GeneralViewModel.Handle) => Part.All,
            null => Part.All,
            _ => Part.None,
        });
    }

    private void OnUploadsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(UploadDefaultsViewModel.EditorErrorKey):
                if (_editorError != null) Ui.Status(_editorError, _uploads.EditorErrorKey is { } key ? _l[key] : null);
                return;
            case nameof(UploadDefaultsViewModel.Saving):
                _editorSave?.SetLabel(_uploads.Saving ? _l["studio.uploadDefaults.saving"] : _l["studio.uploadDefaults.save"]);
                _editorSave?.SetSensitive(!_uploads.Saving);
                return;
        }

        Queue(e.PropertyName switch
        {
            nameof(UploadDefaultsViewModel.Editing) => Part.Editor | Part.Templates,
            nameof(UploadDefaultsViewModel.IsAvailable) => Part.Templates | Part.Editor,
            _ => Part.Templates,
        });
    }

    private void Queue(Part part)
    {
        if (part == Part.None) return;
        var idle = _pending == Part.None;
        _pending |= part;
        if (!idle) return;
        GLib.Functions.IdleAdd(0, () =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
            return false;
        });
    }

    private void Render(Part parts)
    {
        _syncing = true;
        try
        {
            if (parts.HasFlag(Part.Notice)) Notice(_notice, _vm.Notice);
            if (parts.HasFlag(Part.Ownership)) RenderOwnership();
            if (parts.HasFlag(Part.Move)) RenderMove();
            else if (parts.HasFlag(Part.Receivers)) RenderReceivers();
            if (parts.HasFlag(Part.Limits)) RenderLimits();
            if (parts.HasFlag(Part.Editor)) RenderEditor();
            if (parts.HasFlag(Part.Templates)) RenderTemplates();
            if (parts.HasFlag(Part.Danger)) RenderDanger();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void Notice(Gtk.Label label, SettingsNotice? notice)
    {
        label.RemoveCssClass("error");
        label.RemoveCssClass("success");
        if (notice != null) label.AddCssClass(notice.IsError ? "error" : "success");
        Ui.Status(label, notice?.Text(_l));
    }

    private static Gtk.Label Muted(string text)
    {
        var label = Ui.Label(text, dim: true);
        label.AddCssClass("caption");
        return label;
    }

    private Gtk.Entry Entry(string value, Action<string> changed, string? placeholder = null, bool? rtl = null, int max = 0)
    {
        var entry = Gtk.Entry.New();
        entry.SetText(value);
        if (placeholder != null) entry.SetPlaceholderText(placeholder);
        if (max > 0) entry.SetMaxLength(max);
        if (rtl is { } r) Ui.SetTextDirection(entry, r);
        entry.OnChanged += (_, _) =>
        {
            if (!_syncing) changed(entry.GetText());
        };
        return entry;
    }

    private static Gtk.Box Field(string label, Gtk.Widget control)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        box.Append(Ui.Label(label));
        box.Append(control);
        Ui.Say(control is Gtk.Frame f && f.GetChild() is { } inner ? inner : control, label);
        return box;
    }

    private static Gtk.Box Row(params Gtk.Widget[] items)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        foreach (var item in items) row.Append(item);
        return row;
    }

    private void RenderOwnership()
    {
        Ui.Clear(_ownership);
        _ownership.Append(Ui.Label(_vm.OwnershipText(_l)));
        if (_vm.CanMove)
        {
            _ownership.Append(Ui.Label(_l["studio.move.description"], dim: true));
            if (!_vm.MoveOpen)
            {
                var move = Ui.Button(_l["studio.move.title"], () => _ = _vm.OpenMoveAsync());
                move.SetHalign(Gtk.Align.Start);
                _ownership.Append(move);
            }
        }
        else
        {
            _ownership.Append(Ui.Label(_l["studio.general.transferNote"], dim: true));
        }

        if (_vm.CanSeeTeam)
        {
            var team = Ui.Button(_l["studio.tab.permissions"], _openPermissions);
            team.SetHalign(Gtk.Align.Start);
            _ownership.Append(team);
        }
    }

    private void RenderMove()
    {
        Ui.Clear(_moveCard);
        _send = null;
        _moveCard.SetVisible(_vm.MoveOpen && _vm.CanMove);
        if (!_vm.MoveOpen || !_vm.CanMove) return;

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var title = Ui.CardTitle(_l["studio.move.title"]);
        title.SetHexpand(true);
        head.Append(title);
        head.Append(Ui.Button(_l["studio.move.close"], _vm.CloseMove, "flat"));
        _moveCard.Append(head);

        var notice = Ui.Label("");
        Notice(notice, _vm.MoveNotice);
        _moveCard.Append(notice);

        if (_vm.MoveNotYours)
        {
            _moveCard.Append(Ui.Heading(_l["studio.move.notYours.title"]));
            _moveCard.Append(Ui.Label(_l["studio.move.notYours.text"], dim: true));
            return;
        }

        if (_vm.MoveLoading && _vm.Move == null)
        {
            _moveCard.Append(Muted(_l["studio.move.loading"]));
            return;
        }

        if (_vm.MoveLoadErrorKey is { } error)
        {
            _moveCard.Append(Ui.Label(_l[error]));
            var retry = Ui.Button(_l["studio.move.retry"], () => _ = _vm.LoadMoveAsync());
            retry.SetHalign(Gtk.Align.Start);
            _moveCard.Append(retry);
            return;
        }

        if (_vm.Move?.Offer is { } offer)
        {
            var person = _vm.NameOf(offer.To, _l);
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.Append(Ui.Avatar(Initials.For(person), null, 44, person: true));
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
            text.SetHexpand(true);
            text.Append(Ui.Heading(_l.Format("studio.move.open.title", Localizer.Isolate(person))));
            var starting = offer.Status == "accepting";
            text.Append(Ui.Label(_l[starting ? "studio.move.open.starting" : "studio.move.open.text"], dim: true));
            if (!starting && offer.ExpiresAt is { } at)
            {
                var days = ChannelSettingsRules.DaysUntil(at, DateTimeOffset.UtcNow);
                text.Append(Muted(days > 0 ? _l.Plural("studio.move.expiresIn", days) : _l["studio.move.expiresToday"]));
            }

            row.Append(text);
            _moveCard.Append(row);
            if (!starting)
            {
                var withdraw = Ui.Button(_vm.MoveBusy == "withdraw" ? _l["studio.move.sending"] : _l["studio.move.withdraw"], () => _ = _vm.WithdrawAsync());
                withdraw.SetSensitive(_vm.MoveBusy == null);
                withdraw.SetHalign(Gtk.Align.End);
                _moveCard.Append(withdraw);
            }

            return;
        }

        if (_vm.Move?.MovableAt is { } movable)
        {
            _moveCard.Append(Ui.Label(_l.Format("studio.move.movableAt", _l.Date(movable))));
            return;
        }

        // What happens
        _moveCard.Append(Ui.Heading(_l["studio.move.happens.title"]));
        foreach (var line in new[]
                 {
                     _l["studio.move.happens.everything"], _l["studio.move.happens.access"], _l["studio.move.happens.live"],
                     _l.Plural("studio.move.happens.once", ChannelSettingsRules.MoveCooldownDays),
                 })
        {
            var bullet = Ui.Label("•  " + line, dim: true);
            _moveCard.Append(bullet);
        }

        // New owner
        _moveCard.Append(Ui.Label(_l["studio.move.receiver"]));
        if (_vm.Receiver is { } receiver)
        {
            var name = _vm.NameOf(receiver, _l);
            var chosen = Row(Ui.Avatar(Initials.For(name), null, 40, person: true), Ui.Label(name));
            chosen.GetLastChild()!.SetHexpand(true);
            chosen.Append(Ui.Button(_l["studio.move.change"], _vm.ClearReceiver, "flat"));
            chosen.AddCssClass("card");
            chosen.AddCssClass("aun-pad");
            _moveCard.Append(chosen);
        }
        else
        {
            _moveCard.Append(Muted(_l["studio.move.receiverHelp"]));
            var search = Entry(_vm.ReceiverQuery, text => _ = _vm.SearchReceiversAsync(text), _l["studio.move.receiverPlaceholder"], max: 200);
            Ui.Say(search, _l["studio.move.receiver"]);
            _moveCard.Append(search);
            _moveCard.Append(_receivers);
            RenderReceivers();
        }

        // Keep the contact email
        var keep = Gtk.CheckButton.NewWithLabel(_l["studio.move.keepContactEmail"]);
        keep.SetActive(_vm.KeepContactEmail);
        keep.OnToggled += (_, _) =>
        {
            if (!_syncing) _vm.KeepContactEmail = keep.GetActive();
        };
        _moveCard.Append(keep);
        _moveCard.Append(Muted(_l["studio.move.keepContactEmailHelp"]));

        // Type the handle
        var handle = Localizer.Handle(_vm.Handle);
        var typed = Entry(_vm.MoveTyped, text => _vm.MoveTyped = text, rtl: false, max: 200);
        _moveCard.Append(Field(_l.Format("studio.move.confirm", handle), typed));

        _send = Ui.Button(_vm.MoveBusy == "send" ? _l["studio.move.sending"] : _l["studio.move.send"], () => _ = _vm.SendOfferAsync(), "suggested-action");
        _send.SetSensitive(_vm.CanSendOffer);
        _send.SetHalign(Gtk.Align.End);
        _moveCard.Append(_send);
    }

    private void RenderReceivers()
    {
        Ui.Clear(_receivers);
        if (_vm.Receiver != null) return;
        foreach (var person in _vm.Receivers)
        {
            var name = _vm.NameOf(person, _l);
            var button = Gtk.Button.New();
            button.AddCssClass("flat");
            button.SetChild(Row(Ui.Avatar(Initials.For(name), null, 32, person: true), Ui.Label(name)));
            button.OnClicked += (_, _) => _vm.ChooseReceiver(person);
            Ui.Say(button, _l.Format("studio.move.choose", name));
            _receivers.Append(button);
        }

        if (_vm.NoAdmins)
        {
            _receivers.Append(Ui.Label(_l["studio.move.noAdmins"]));
            var team = Ui.Button(_l["studio.move.openTeam"], _openPermissions);
            team.SetHalign(Gtk.Align.Start);
            _receivers.Append(team);
        }
        else if (_vm.ReceiversLoaded && _vm.Receivers.Count == 0)
        {
            _receivers.Append(Muted(_l["studio.move.noMatches"]));
        }
    }

    private void RenderLimits()
    {
        Ui.Clear(_limits);
        if (_vm.LimitsText(_l) is { } text) _limits.Append(Ui.Label(text));
        else _limits.Append(Muted(_l["studio.general.limitsLoading"]));
    }

    private void RenderTemplates()
    {
        Ui.Clear(_templates);
        _uploadsCard.SetVisible(_uploads.IsAvailable);
        if (!_uploads.IsAvailable) return;
        if (_uploads.Notice is { } notice)
        {
            var line = Ui.Label("");
            Notice(line, notice);
            _templates.Append(line);
        }

        if (_uploads.IsLoading && !_uploads.Loaded)
        {
            _templates.Append(Muted(_l["studio.uploadDefaults.loading"]));
            return;
        }

        if (_uploads.LoadFailed)
        {
            var error = Ui.Label(_l["studio.uploadDefaults.loadFailed"]);
            error.AddCssClass("error");
            _templates.Append(error);
            var retry = Ui.Button(_l["studio.uploadDefaults.retry"], () => _ = _uploads.LoadAsync(force: true));
            retry.SetHalign(Gtk.Align.Start);
            _templates.Append(retry);
            return;
        }

        if (_uploads.Loaded && _uploads.Templates.Count == 0 && _uploads.Editing == null)
        {
            var empty = Ui.Card(8);
            empty.Append(Ui.Heading(_l["studio.uploadDefaults.empty.title"]));
            empty.Append(Ui.Label(_l["studio.uploadDefaults.empty.body"], dim: true));
            var first = Ui.Button(_l["studio.uploadDefaults.createFirst"], _uploads.New, "suggested-action");
            first.SetHalign(Gtk.Align.Start);
            empty.Append(first);
            _templates.Append(empty);
            return;
        }

        var grid = Gtk.FlowBox.New();
        grid.SetSelectionMode(Gtk.SelectionMode.None);
        grid.SetMaxChildrenPerLine(3);
        grid.SetMinChildrenPerLine(1);
        grid.SetColumnSpacing(12);
        grid.SetRowSpacing(12);
        grid.SetHomogeneous(true);
        foreach (var template in _uploads.Templates) grid.Append(TemplateCard(template));
        _templates.Append(grid);
    }

    private Gtk.Widget TemplateCard(UploadTemplate template)
    {
        var lang = _l.Language == "ar" ? "ar" : "en";
        var name = template.NameIn(lang);
        var card = Ui.Card(8);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Ui.Heading(name);
        title.SetWrap(true);
        title.SetHexpand(true);
        head.Append(title);
        if (_uploads.IsDefault(template)) head.Append(Ui.Pill(_l["studio.uploadDefaults.default"], "good"));
        card.Append(head);
        if (template.Description.Length > 0) card.Append(Ui.Label(template.Description, dim: true));
        if (template.Category is { } category) card.Append(Muted(_l.Format("studio.uploadDefaults.categoryLabel", _l["studio.category." + category])));
        if (template.Tags.Count > 0)
        {
            var tags = Gtk.FlowBox.New();
            tags.SetSelectionMode(Gtk.SelectionMode.None);
            tags.SetColumnSpacing(4);
            tags.SetRowSpacing(4);
            foreach (var tag in template.Tags.Take(3)) tags.Append(Ui.Pill(tag, "quiet"));
            if (template.Tags.Count > 3) tags.Append(Muted(_l.Plural("studio.uploadDefaults.moreTags", template.Tags.Count - 3)));
            card.Append(tags);
        }

        card.Append(Muted(_l.Plural("studio.uploadDefaults.used", template.UsageCount)));
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        var edit = Ui.Button(_l["studio.uploadDefaults.edit"], () => _uploads.Edit(template));
        Ui.Say(edit, _l.Format("studio.uploadDefaults.editName", name));
        actions.Append(edit);
        if (!_uploads.IsDefault(template))
        {
            var makeDefault = Ui.Button(_l["studio.uploadDefaults.setDefault"], () => _ = _uploads.SetDefaultAsync(template), "flat");
            makeDefault.SetSensitive(_uploads.Busy == null);
            actions.Append(makeDefault);
        }

        var delete = Ui.Button(_l["studio.uploadDefaults.delete"], () => _ = _uploads.DeleteAsync(template), "flat");
        delete.AddCssClass("destructive-action");
        delete.SetSensitive(_uploads.Busy == null);
        Ui.Say(delete, _l.Format("studio.uploadDefaults.deleteName", name));
        actions.Append(delete);
        card.Append(actions);
        return card;
    }

    private void RenderEditor()
    {
        Ui.Clear(_editor);
        _editorError = null;
        _editorSave = null;
        _insertInto = null;
        var shown = _uploads.Editing != null && _uploads.IsAvailable;
        var changed = _editor.GetVisible() != shown;
        _editor.SetVisible(shown);
        _settings.SetVisible(!shown);
        // The form opens at its top; closing it returns to the templates
        if (changed) ScrollTo("uploadDefaults");
        if (!shown || _uploads.Editing is not { } draft) return;
        _editor.AddCssClass("card");
        _editor.AddCssClass("aun-pad");
        _editor.Append(Ui.Heading(_l[_uploads.IsNew ? "studio.uploadDefaults.editor.create" : "studio.uploadDefaults.editor.edit"]));

        // Template information
        _editor.Append(Ui.CardTitle(_l["studio.uploadDefaults.info"]));
        var names = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        names.SetHomogeneous(true);
        names.Append(Field(_l["studio.uploadDefaults.nameEn"], Entry(draft.NameEn, t => draft.NameEn = t, _l["studio.uploadDefaults.namePlaceholder"], rtl: false)));
        names.Append(Field(_l["studio.uploadDefaults.nameAr"], Entry(draft.NameAr, t => draft.NameAr = t, _l["studio.uploadDefaults.namePlaceholder"], rtl: true)));
        _editor.Append(names);
        _editor.Append(Field(_l["studio.uploadDefaults.description"], TextArea(draft.Description, null, 60, t => draft.Description = t)));
        var isDefault = Gtk.CheckButton.NewWithLabel(_l["studio.uploadDefaults.isDefault"]);
        isDefault.SetActive(draft.IsDefault);
        isDefault.OnToggled += (_, _) => draft.IsDefault = isDefault.GetActive();
        _editor.Append(isDefault);

        // Variables
        _editor.Append(VariableGuide());

        // Video metadata
        _editor.Append(Ui.CardTitle(_l["studio.uploadDefaults.metadata"]));
        var titles = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        titles.SetHomogeneous(true);
        var titleEn = Entry(draft.TitleEn, t => draft.TitleEn = t, _l["studio.uploadDefaults.titlePlaceholder"], rtl: false);
        var titleAr = Entry(draft.TitleAr, t => draft.TitleAr = t, _l["studio.uploadDefaults.titlePlaceholder"], rtl: true);
        titles.Append(Field(_l["studio.uploadDefaults.titleEn"], Insertable(titleEn)));
        titles.Append(Field(_l["studio.uploadDefaults.titleAr"], Insertable(titleAr)));
        _editor.Append(titles);
        var descriptions = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        descriptions.SetHomogeneous(true);
        descriptions.Append(Field(_l["studio.uploadDefaults.descriptionEn"], TextArea(draft.DescriptionEn, false, 90, t => draft.DescriptionEn = t)));
        descriptions.Append(Field(_l["studio.uploadDefaults.descriptionAr"], TextArea(draft.DescriptionAr, true, 90, t => draft.DescriptionAr = t)));
        _editor.Append(descriptions);

        _editor.Append(Field(_l["studio.tags.label"], new TagField(_l, _uploads.TagField).Box));

        var categories = new[] { (string?)null }.Concat(StudioCatalog.Categories).ToList();
        if (draft.Category is { } current && !categories.Contains(current)) categories.Add(current);
        var category = Choice(categories.Select(c => c == null ? _l["studio.uploadDefaults.selectCategory"] : _l["studio.category." + c]).ToList(),
            categories.IndexOf(draft.Category), i => draft.Category = categories[i]);
        var visibility = Choice(UploadTemplate.Visibilities.Select(v => _l["studio.uploadDefaults.visibility." + v]).ToList(),
            UploadTemplate.Visibilities.ToList().IndexOf(draft.Visibility), i => draft.Visibility = UploadTemplate.Visibilities[i]);
        var language = Choice(UploadTemplate.Languages.Select(v => _l["studio.uploadDefaults.language." + v]).ToList(),
            UploadTemplate.Languages.ToList().IndexOf(draft.Language), i => draft.Language = UploadTemplate.Languages[i]);
        var choices = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        choices.SetHomogeneous(true);
        choices.Append(Field(_l["studio.uploadDefaults.category"], category));
        choices.Append(Field(_l["studio.uploadDefaults.visibility"], visibility));
        choices.Append(Field(_l["studio.uploadDefaults.language"], language));
        _editor.Append(choices);

        _editorError = Ui.Label("");
        _editorError.AddCssClass("error");
        Ui.Status(_editorError, _uploads.EditorErrorKey is { } key ? _l[key] : null);
        _editorSave = Ui.Button(_uploads.Saving ? _l["studio.uploadDefaults.saving"] : _l["studio.uploadDefaults.save"], () => _ = _uploads.SaveAsync(), "suggested-action");
        _editorSave.SetSensitive(!_uploads.Saving);
        _editor.Append(Ui.PageSave(_editorSave, _editorError, Ui.Button(_l["studio.uploadDefaults.cancel"], _uploads.CancelEdit)));
    }

    /// <summary>A title or description field the variable guide's Insert writes into (the last one focused).</summary>
    private Gtk.Widget Insertable(Gtk.Widget field)
    {
        var focus = Gtk.EventControllerFocus.New();
        focus.OnEnter += (_, _) => _insertInto = field;
        field.AddController(focus);
        _insertInto ??= field;
        return field;
    }

    private void Insert(string token)
    {
        switch (_insertInto)
        {
            case Gtk.Entry entry:
                var at = entry.GetPosition();
                entry.InsertText(token, -1, ref at);
                entry.SetPosition(at);
                entry.GrabFocus();
                break;
            case Gtk.TextView view:
                view.GetBuffer().InsertAtCursor(token, -1);
                view.GrabFocus();
                break;
        }
    }

    private Gtk.Widget VariableGuide()
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        body.Append(Muted(_l["studio.uploadDefaults.guideHelp"]));
        foreach (var group in TemplateVariable.Groups)
        {
            body.Append(Ui.Label(_l["studio.uploadDefaults.group." + group]));
            foreach (var variable in TemplateVariable.All.Where(v => v.Group == group))
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var token = Gtk.Label.New(variable.Token);
                token.AddCssClass("monospace");
                token.SetDirection(Gtk.TextDirection.Ltr);
                token.SetSelectable(true);
                row.Append(token);
                if (variable.RequiresInput) row.Append(Ui.Pill(_l["studio.uploadDefaults.requiresInput"], "quiet"));
                var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                text.SetHexpand(true);
                text.Append(Ui.Label(_l["studio.uploadDefaults.variable." + variable.Key]));
                text.Append(Muted(_l.Format("studio.uploadDefaults.example", _l["studio.uploadDefaults.variable." + variable.Key + ".example"])));
                row.Append(text);
                var insert = Ui.Button(_l["studio.uploadDefaults.insert"], () => Insert(variable.Token), "flat");
                Ui.Say(insert, _l.Format("studio.uploadDefaults.insertLabel", variable.Token));
                row.Append(insert);
                body.Append(row);
            }
        }

        var guide = new Disclosure(_l, _l["studio.uploadDefaults.guide"] + "  " + _l.Plural("studio.uploadDefaults.guideCount", TemplateVariable.All.Count), body);
        return guide.Root;
    }

    private Gtk.Widget TextArea(string value, bool? rtl, int height, Action<string> changed)
    {
        var view = Gtk.TextView.New();
        var buffer = view.GetBuffer();
        view.SetWrapMode(Gtk.WrapMode.WordChar);
        view.SetSizeRequest(-1, height);
        view.SetTopMargin(6);
        view.SetBottomMargin(6);
        view.SetLeftMargin(8);
        view.SetRightMargin(8);
        if (rtl is { } r) Ui.SetTextDirection(view, r);
        buffer.SetText(value, -1);
        buffer.OnChanged += (_, _) =>
        {
            buffer.GetBounds(out var s, out var e);
            changed(buffer.GetText(s, e, false));
        };
        if (rtl != null) Insertable(view);
        var frame = Gtk.Frame.New(null);
        frame.SetChild(view);
        return frame;
    }

    private static Gtk.DropDown Choice(IReadOnlyList<string> labels, int selected, Action<int> chosen)
    {
        var drop = Gtk.DropDown.NewFromStrings(labels.ToArray());
        drop.SetSelected((uint)Math.Max(0, selected));
        drop.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected") chosen((int)drop.GetSelected());
        };
        return drop;
    }

    private void RenderDanger()
    {
        Ui.Clear(_danger);
        _confirmDelete = null;
        _deleteFailed = null;
        _danger.SetVisible(_vm.CanDelete);
        if (!_vm.CanDelete) return;
        var title = Ui.CardTitle(_l["studio.general.danger"]);
        title.AddCssClass("error");
        _danger.Append(title);
        _danger.Append(Ui.Label(_l["studio.general.dangerBody"], dim: true));
        if (!_vm.DeleteOpen)
        {
            var open = Ui.Button(_l["studio.general.deleteButton"], _vm.OpenDelete, "destructive-action");
            open.SetHalign(Gtk.Align.Start);
            _danger.Append(open);
            return;
        }

        var name = Localizer.Isolate(_vm.DeleteName);
        _danger.Append(Ui.Heading(_l["studio.general.delete.title"]));
        _danger.Append(Ui.Label(_l.Format("studio.general.delete.body", name)));
        if (_vm.Channel?.IsMain == true)
        {
            var others = _vm.OtherChannels;
            if (others.Count > 0)
            {
                var index = Math.Max(0, others.ToList().FindIndex(c => c.Id == _vm.NewMainId));
                var main = Choice(others.Select(c => c.Name).ToList(), index, i => _vm.NewMainId = others[i].Id);
                _danger.Append(Field(_l["studio.general.delete.newMain"], main));
                _danger.Append(Muted(_l.Format("studio.general.delete.mainNote", Localizer.Isolate(others[index].Name))));
            }
            else
            {
                _danger.Append(Muted(_l["studio.general.delete.onlyNote"]));
            }
        }

        var typed = Entry(_vm.DeleteTyped, text => _vm.DeleteTyped = text, max: 200);
        typed.SetSensitive(!_vm.Deleting);
        typed.OnActivate += (_, _) => _ = _vm.DeleteAsync();
        _danger.Append(Field(_l.Format("studio.general.delete.confirmLabel", name), typed));
        _deleteFailed = Ui.Label(_l["studio.general.delete.failed"]);
        _deleteFailed.AddCssClass("error");
        _deleteFailed.SetVisible(_vm.DeleteFailed);
        _danger.Append(_deleteFailed);

        var bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        bar.SetHalign(Gtk.Align.End);
        var cancel = Ui.Button(_l["studio.general.delete.cancel"], _vm.CancelDelete);
        cancel.SetSensitive(!_vm.Deleting);
        bar.Append(cancel);
        _confirmDelete = Ui.Button(_l[_vm.Deleting ? "studio.general.delete.deleting" : "studio.general.delete.confirm"], () => _ = _vm.DeleteAsync(), "destructive-action");
        _confirmDelete.SetSensitive(_vm.CanConfirmDelete);
        bar.Append(_confirmDelete);
        _danger.Append(bar);
    }

    /// <summary>Scrolls a card into view (CI frames).</summary>
    public void ScrollTo(string section)
    {
        if (!_cards.TryGetValue(section, out var card) || _scroll.GetVadjustment() is not { } v) return;
        GLib.Functions.TimeoutAdd(0, 300, () =>
        {
            if (_editor.GetVisible()) v.SetValue(0);
            else if (card.ComputeBounds(_page, out var at)) v.SetValue(Math.Min(Math.Max(0, at.GetY() - 12), v.GetUpper() - v.GetPageSize()));
            return false;
        });
    }
}
