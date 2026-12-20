using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Settings;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Settings → General, as on the web and on Linux: Ownership with Move channel, Upload limits, Upload defaults (the
/// account's templates and their editor) and the owner's Delete channel. Rebuilt in parts, coalesced on the dispatcher;
/// typing never rebuilds the field being typed in.
/// </summary>
internal sealed class StudioGeneralPage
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
    private readonly DispatcherQueue _queue;
    private readonly TextBlock _notice = Notice();
    // The page's cards, or (while a template is edited) the template's form alone, so its Save ends what is on screen
    private readonly StackPanel _settings = new() { Spacing = 16 };
    private readonly Dictionary<string, FrameworkElement> _cards = new(StringComparer.Ordinal);
    private readonly StackPanel _ownership = new() { Spacing = 10 };
    private readonly StackPanel _move = new() { Spacing = 12 };
    private readonly FrameworkElement _moveCard;
    private readonly StackPanel _receivers = new() { Spacing = 6 };
    private readonly StackPanel _limits = new() { Spacing = 6 };
    private readonly FrameworkElement _uploadsCard;
    private readonly StackPanel _templates = new() { Spacing = 10 };
    private readonly StackPanel _editor = new() { Spacing = 12 };
    private readonly StackPanel _danger = new() { Spacing = 12 };
    private readonly FrameworkElement _dangerCard;
    private Button? _send;
    private Button? _confirmDelete;
    private TextBlock? _deleteFailed;
    private TextBlock? _editorError;
    private Button? _editorSave;
    private TextBox? _insertInto;
    private Part _pending;
    private bool _syncing;

    public StudioGeneralPage(Localizer l, GeneralViewModel vm, Func<XamlRoot?> root, Action openPermissions)
    {
        _l = l;
        _vm = vm;
        _uploads = vm.UploadDefaults;
        _openPermissions = openPermissions;
        _queue = DispatcherQueue.GetForCurrentThread();
        _vm.Confirm = ConfirmKeys.For(root, l);
        _vm.Language = () => l.Language;
        _uploads.Confirm = ConfirmKeys.For(root, l);
        _uploads.Language = () => l.Language;

        Root = new StackPanel { Spacing = 16, Padding = new Thickness(20) };
        AutomationProperties.SetAutomationId(Root, "GeneralPage");
        Root.Children.Add(Ui.Heading(l["studio.general.heading"]));
        AutomationProperties.SetAutomationId(_notice, "GeneralNotice");
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        Root.Children.Add(_notice);
        Root.Children.Add(_settings);
        Root.Children.Add(_editor);
        _editor.Visibility = Visibility.Collapsed;

        Section("ownership", l["studio.general.ownership"], "GeneralOwnership", _ownership);
        _moveCard = Section("move", null, "GeneralMove", _move);
        Section("limits", l["studio.general.limits"], "GeneralLimits", _limits);

        var uploads = new StackPanel { Spacing = 12 };
        uploads.Children.Add(Ui.Text(l["studio.general.uploadDefaultsBody"], dim: true));
        uploads.Children.Add(Ui.Text(l["studio.uploadDefaults.body"], dim: true));
        var create = Ui.Button(l["studio.uploadDefaults.create"], _uploads.New, accent: true, id: "TemplateCreate");
        uploads.Children.Add(create);
        uploads.Children.Add(_templates);
        _uploadsCard = Section("uploadDefaults", l["studio.general.uploadDefaults"], "GeneralUploadDefaults", uploads);
        _dangerCard = Section("danger", null, "GeneralDanger", _danger);

        _vm.PropertyChanged += OnChanged;
        _uploads.PropertyChanged += OnUploadsChanged;
        Render(Part.All);
    }

    public StackPanel Root { get; }

    /// <summary>Nothing is loading or waiting to be drawn, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && !_vm.MoveLoading && _vm.MoveBusy == null && !_uploads.IsLoading && !_uploads.Saving && _pending == Part.None;

    private FrameworkElement Section(string key, string? title, string id, StackPanel body)
    {
        var all = new StackPanel { Spacing = 12 };
        if (title != null)
        {
            var heading = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            all.Children.Add(heading);
        }

        all.Children.Add(body);
        var card = LanternGlass.Card(all);
        AutomationProperties.SetAutomationId(card, id);
        _settings.Children.Add(card);
        _cards[key] = card;
        return card;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GeneralViewModel.MoveTyped):
            case nameof(GeneralViewModel.CanSendOffer):
                if (_send != null) _send.IsEnabled = _vm.CanSendOffer;
                return;
            case nameof(GeneralViewModel.DeleteTyped):
            case nameof(GeneralViewModel.CanConfirmDelete):
            case nameof(GeneralViewModel.DeleteConfirmed):
                if (_confirmDelete != null) _confirmDelete.IsEnabled = _vm.CanConfirmDelete;
                return;
            case nameof(GeneralViewModel.DeleteFailed):
                // Typing again hides the error in place: rebuilding the card would take the focus from the field
                if (_deleteFailed != null) _deleteFailed.Visibility = _vm.DeleteFailed ? Visibility.Visible : Visibility.Collapsed;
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
                if (_editorSave != null)
                {
                    _editorSave.Content = _uploads.Saving ? _l["studio.uploadDefaults.saving"] : _l["studio.uploadDefaults.save"];
                    _editorSave.IsEnabled = !_uploads.Saving;
                }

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
        // Coalesced and after the event that changed it, so a combo box is never rebuilt inside its own handler
        var first = _pending == Part.None;
        _pending |= part;
        if (!first) return;
        _queue.TryEnqueue(() =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
        });
    }

    private void Render(Part parts)
    {
        _syncing = true;
        try
        {
            if (parts.HasFlag(Part.Notice)) Show(_notice, _vm.Notice);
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

    private static TextBlock Notice() => new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    private void Show(TextBlock line, SettingsNotice? notice)
    {
        line.Foreground = notice is { IsError: true } ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("SystemFillColorSuccessBrush");
        Ui.Status(line, notice?.Text(_l));
    }

    private static TextBlock Muted(string text) => new()
    {
        Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush"),
        TextReadingOrder = TextReadingOrder.DetectFromContent, VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Error(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("SystemFillColorCriticalBrush") };

    private static Border Pill(string text, string tone)
    {
        var brush = Ui.Brush(tone == "good" ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush");
        return new Border
        {
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = brush },
            Padding = new Thickness(10, 2, 10, 2), CornerRadius = new CornerRadius(999), BorderThickness = new Thickness(1), BorderBrush = brush,
            Background = LanternGlass.Res("StudioSelectedBrush"), VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private TextBox Entry(string value, Action<string> changed, string? placeholder = null, FlowDirection? direction = null, int max = 0, string? id = null)
    {
        var box = new TextBox { Text = value, PlaceholderText = placeholder ?? "", MaxLength = max };
        if (direction is { } d) box.FlowDirection = d;
        if (id != null) AutomationProperties.SetAutomationId(box, id);
        box.TextChanged += (_, _) =>
        {
            if (!_syncing) changed(box.Text);
        };
        return box;
    }

    private static StackPanel Field(string label, FrameworkElement control)
    {
        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        box.Children.Add(control);
        if (string.IsNullOrEmpty(AutomationProperties.GetName(control))) AutomationProperties.SetName(control, label);
        return box;
    }

    private static Grid Columns(params FrameworkElement[] fields)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < fields.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(fields[i], i);
            grid.Children.Add(fields[i]);
        }

        return grid;
    }

    private ComboBox Choice(IEnumerable<string> items, int selected, string name, Action<int> chosen, string? id = null)
    {
        var box = new ComboBox { MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var i in items) box.Items.Add(i);
        box.SelectedIndex = Math.Max(0, selected);
        AutomationProperties.SetName(box, name);
        if (id != null) AutomationProperties.SetAutomationId(box, id);
        box.SelectionChanged += (_, _) =>
        {
            if (!_syncing && box.SelectedIndex >= 0) chosen(box.SelectedIndex);
        };
        return box;
    }

    private static Grid Line(FrameworkElement start, params FrameworkElement[] end)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(start);
        for (var i = 0; i < end.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(end[i], i + 1);
            end[i].VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(end[i]);
        }

        return grid;
    }

    private static StackPanel Person(string name, double size)
    {
        var row = Ui.Row(10);
        row.Children.Add(LanternGlass.Avatar(Initials.For(name), null, size, person: true));
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        return row;
    }

    private void RenderOwnership()
    {
        _ownership.Children.Clear();
        _ownership.Children.Add(Ui.Text(_vm.OwnershipText(_l)));
        if (_vm.CanMove)
        {
            _ownership.Children.Add(Ui.Text(_l["studio.move.description"], dim: true));
            if (!_vm.MoveOpen) _ownership.Children.Add(Ui.Button(_l["studio.move.title"], () => _vm.OpenMoveAsync(), id: "GeneralMoveOpen"));
        }
        else
        {
            _ownership.Children.Add(Ui.Text(_l["studio.general.transferNote"], dim: true));
        }

        if (_vm.CanSeeTeam) _ownership.Children.Add(Ui.Button(_l["studio.tab.permissions"], _openPermissions, id: "GeneralOpenPermissions"));
    }

    private void RenderMove()
    {
        _move.Children.Clear();
        _send = null;
        _moveCard.Visibility = _vm.MoveOpen && _vm.CanMove ? Visibility.Visible : Visibility.Collapsed;
        if (!_vm.MoveOpen || !_vm.CanMove) return;

        var title = new TextBlock { Text = _l["studio.move.title"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        _move.Children.Add(Line(title, Ui.Button(_l["studio.move.close"], _vm.CloseMove, id: "MoveClose")));

        var notice = Notice();
        AutomationProperties.SetAutomationId(notice, "MoveNotice");
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
        Show(notice, _vm.MoveNotice);
        _move.Children.Add(notice);

        if (_vm.MoveNotYours)
        {
            _move.Children.Add(Ui.Heading(_l["studio.move.notYours.title"]));
            _move.Children.Add(Ui.Text(_l["studio.move.notYours.text"], dim: true));
            return;
        }

        if (_vm.MoveLoading && _vm.Move == null)
        {
            _move.Children.Add(Muted(_l["studio.move.loading"]));
            return;
        }

        if (_vm.MoveLoadErrorKey is { } error)
        {
            _move.Children.Add(Ui.Text(_l[error]));
            _move.Children.Add(Ui.Button(_l["studio.move.retry"], () => _vm.LoadMoveAsync(), id: "MoveRetry"));
            return;
        }

        if (_vm.Move?.Offer is { } offer)
        {
            var person = _vm.NameOf(offer.To, _l);
            var text = new StackPanel { Spacing = 4 };
            text.Children.Add(new TextBlock { Text = _l.Format("studio.move.open.title", Localizer.Isolate(person)), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var starting = offer.Status == "accepting";
            text.Children.Add(Ui.Text(_l[starting ? "studio.move.open.starting" : "studio.move.open.text"], dim: true));
            if (!starting && offer.ExpiresAt is { } at)
            {
                var days = ChannelSettingsRules.DaysUntil(at, DateTimeOffset.UtcNow);
                text.Children.Add(Muted(days > 0 ? _l.Plural("studio.move.expiresIn", days) : _l["studio.move.expiresToday"]));
            }

            var row = Ui.Row(12);
            row.Children.Add(LanternGlass.Avatar(Initials.For(person), null, 44, person: true));
            row.Children.Add(text);
            AutomationProperties.SetAutomationId(row, "MoveOffer");
            _move.Children.Add(row);
            if (!starting)
            {
                var withdraw = Ui.Button(_vm.MoveBusy == "withdraw" ? _l["studio.move.sending"] : _l["studio.move.withdraw"], () => _vm.WithdrawAsync(), id: "MoveWithdraw");
                withdraw.IsEnabled = _vm.MoveBusy == null;
                withdraw.HorizontalAlignment = HorizontalAlignment.Right;
                _move.Children.Add(withdraw);
            }

            return;
        }

        if (_vm.Move?.MovableAt is { } movable)
        {
            _move.Children.Add(Ui.Text(_l.Format("studio.move.movableAt", _l.Date(movable))));
            return;
        }

        // What happens
        _move.Children.Add(new TextBlock { Text = _l["studio.move.happens.title"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        foreach (var line in new[]
                 {
                     _l["studio.move.happens.everything"], _l["studio.move.happens.access"], _l["studio.move.happens.live"],
                     _l.Plural("studio.move.happens.once", ChannelSettingsRules.MoveCooldownDays),
                 })
        {
            _move.Children.Add(Ui.Text("•  " + line, dim: true));
        }

        // New owner
        _move.Children.Add(new TextBlock { Text = _l["studio.move.receiver"] });
        if (_vm.Receiver is { } receiver)
        {
            var chosen = Ui.Card(0);
            chosen.Children.Add(Line(Person(_vm.NameOf(receiver, _l), 40), Ui.Button(_l["studio.move.change"], _vm.ClearReceiver, id: "MoveReceiverChange")));
            AutomationProperties.SetAutomationId(chosen, "MoveReceiver");
            _move.Children.Add(chosen);
        }
        else
        {
            _move.Children.Add(Muted(_l["studio.move.receiverHelp"]));
            var search = Entry(_vm.ReceiverQuery, text => Ui.Observe(_vm.SearchReceiversAsync(text), "SearchReceiversAsync"), _l["studio.move.receiverPlaceholder"], max: 200, id: "MoveReceiverSearch");
            AutomationProperties.SetName(search, _l["studio.move.receiver"]);
            _move.Children.Add(search);
            _move.Children.Add(_receivers);
            RenderReceivers();
        }

        // Keep the contact email
        var keep = new CheckBox { Content = _l["studio.move.keepContactEmail"], IsChecked = _vm.KeepContactEmail };
        AutomationProperties.SetAutomationId(keep, "MoveKeepEmail");
        keep.Checked += (_, _) =>
        {
            if (!_syncing) _vm.KeepContactEmail = true;
        };
        keep.Unchecked += (_, _) =>
        {
            if (!_syncing) _vm.KeepContactEmail = false;
        };
        _move.Children.Add(keep);
        _move.Children.Add(Muted(_l["studio.move.keepContactEmailHelp"]));

        // Type the handle
        var handle = Localizer.IsolateLtr("@" + (_vm.Handle ?? ""));
        var typed = Entry(_vm.MoveTyped, text => _vm.MoveTyped = text, direction: FlowDirection.LeftToRight, max: 200, id: "MoveConfirm");
        _move.Children.Add(Field(_l.Format("studio.move.confirm", handle), typed));

        _send = Ui.Button(_vm.MoveBusy == "send" ? _l["studio.move.sending"] : _l["studio.move.send"], () => _vm.SendOfferAsync(), accent: true, id: "MoveSend");
        _send.IsEnabled = _vm.CanSendOffer;
        _send.HorizontalAlignment = HorizontalAlignment.Right;
        _move.Children.Add(_send);
    }

    private void RenderReceivers()
    {
        _receivers.Children.Clear();
        if (_vm.Receiver != null) return;
        foreach (var person in _vm.Receivers)
        {
            var name = _vm.NameOf(person, _l);
            var button = new Button { Content = Person(name, 32), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, _l.Format("studio.move.choose", name));
            AutomationProperties.SetAutomationId(button, "MoveChoose-" + person.UserId);
            button.Click += (_, _) => _vm.ChooseReceiver(person);
            _receivers.Children.Add(button);
        }

        if (_vm.NoAdmins)
        {
            _receivers.Children.Add(Ui.Text(_l["studio.move.noAdmins"]));
            _receivers.Children.Add(Ui.Button(_l["studio.move.openTeam"], _openPermissions, id: "MoveOpenTeam"));
        }
        else if (_vm.ReceiversLoaded && _vm.Receivers.Count == 0)
        {
            _receivers.Children.Add(Muted(_l["studio.move.noMatches"]));
        }
    }

    private void RenderLimits()
    {
        _limits.Children.Clear();
        if (_vm.LimitsText(_l) is { } text) _limits.Children.Add(Ui.Text(text));
        else _limits.Children.Add(Muted(_l["studio.general.limitsLoading"]));
    }

    private void RenderTemplates()
    {
        _templates.Children.Clear();
        _uploadsCard.Visibility = _uploads.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        if (!_uploads.IsAvailable) return;
        if (_uploads.Notice is { } notice)
        {
            var line = Notice();
            Show(line, notice);
            _templates.Children.Add(line);
        }

        if (_uploads.IsLoading && !_uploads.Loaded)
        {
            _templates.Children.Add(Muted(_l["studio.uploadDefaults.loading"]));
            return;
        }

        if (_uploads.LoadFailed)
        {
            _templates.Children.Add(Error(_l["studio.uploadDefaults.loadFailed"]));
            _templates.Children.Add(Ui.Button(_l["studio.uploadDefaults.retry"], () => _uploads.LoadAsync(force: true), id: "TemplatesRetry"));
            return;
        }

        if (_uploads.Loaded && _uploads.Templates.Count == 0 && _uploads.Editing == null)
        {
            var empty = Ui.Card(8);
            empty.Children.Add(new TextBlock { Text = _l["studio.uploadDefaults.empty.title"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            empty.Children.Add(Ui.Text(_l["studio.uploadDefaults.empty.body"], dim: true));
            empty.Children.Add(Ui.Button(_l["studio.uploadDefaults.createFirst"], _uploads.New, accent: true, id: "TemplateCreateFirst"));
            _templates.Children.Add(empty);
            return;
        }

        var grid = new WrapRow();
        foreach (var template in _uploads.Templates) grid.Children.Add(TemplateCard(template));
        _templates.Children.Add(grid);
    }

    private FrameworkElement TemplateCard(UploadTemplate template)
    {
        var lang = _l.Language == "ar" ? "ar" : "en";
        var name = template.NameIn(lang);
        var card = Ui.Card(8);
        card.Width = 300;
        AutomationProperties.SetAutomationId(card, "Template-" + template.Id);
        var title = new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        card.Children.Add(_uploads.IsDefault(template) ? Line(title, Pill(_l["studio.uploadDefaults.default"], "good")) : (FrameworkElement)title);
        if (template.Description.Length > 0) card.Children.Add(Ui.Text(template.Description, dim: true));
        if (template.Category is { } category) card.Children.Add(Muted(_l.Format("studio.uploadDefaults.categoryLabel", _l["studio.category." + category])));
        if (template.Tags.Count > 0)
        {
            var tags = new WrapRow();
            foreach (var tag in template.Tags.Take(3)) tags.Children.Add(Pill(tag, "quiet"));
            if (template.Tags.Count > 3) tags.Children.Add(Muted(_l.Plural("studio.uploadDefaults.moreTags", template.Tags.Count - 3)));
            card.Children.Add(tags);
        }

        card.Children.Add(Muted(_l.Plural("studio.uploadDefaults.used", template.UsageCount)));
        var actions = Ui.Row(6);
        actions.Children.Add(Ui.Button(_l["studio.uploadDefaults.edit"], () => _uploads.Edit(template), name: _l.Format("studio.uploadDefaults.editName", name), id: "TemplateEdit-" + template.Id));
        if (!_uploads.IsDefault(template))
        {
            var makeDefault = Ui.Button(_l["studio.uploadDefaults.setDefault"], () => _uploads.SetDefaultAsync(template), id: "TemplateDefault-" + template.Id);
            makeDefault.IsEnabled = _uploads.Busy == null;
            actions.Children.Add(makeDefault);
        }

        var delete = Ui.Button(_l["studio.uploadDefaults.delete"], () => _uploads.DeleteAsync(template), name: _l.Format("studio.uploadDefaults.deleteName", name), id: "TemplateDelete-" + template.Id);
        delete.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        delete.IsEnabled = _uploads.Busy == null;
        actions.Children.Add(delete);
        card.Children.Add(actions);
        return card;
    }

    private void RenderEditor()
    {
        _editor.Children.Clear();
        _editorError = null;
        _editorSave = null;
        _insertInto = null;
        var shown = _uploads.Editing != null && _uploads.IsAvailable;
        var changed = _editor.Visibility == Visibility.Visible != shown;
        _editor.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        _settings.Visibility = shown ? Visibility.Collapsed : Visibility.Visible;
        // The form opens at its top; closing it returns to the templates
        if (changed) _queue.TryEnqueue(() => ScrollTo("uploadDefaults"));
        if (!shown || _uploads.Editing is not { } draft) return;
        var card = Ui.Card(12);
        AutomationProperties.SetAutomationId(card, "TemplateEditor");
        card.Children.Add(Ui.Heading(_l[_uploads.IsNew ? "studio.uploadDefaults.editor.create" : "studio.uploadDefaults.editor.edit"]));

        // Template information
        card.Children.Add(new TextBlock { Text = _l["studio.uploadDefaults.info"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        card.Children.Add(Columns(
            Field(_l["studio.uploadDefaults.nameEn"], Entry(draft.NameEn, t => draft.NameEn = t, _l["studio.uploadDefaults.namePlaceholder"], FlowDirection.LeftToRight, id: "TemplateNameEn")),
            Field(_l["studio.uploadDefaults.nameAr"], Entry(draft.NameAr, t => draft.NameAr = t, _l["studio.uploadDefaults.namePlaceholder"], FlowDirection.RightToLeft, id: "TemplateNameAr"))));
        card.Children.Add(Field(_l["studio.uploadDefaults.description"], TextArea(draft.Description, null, 60, t => draft.Description = t, "TemplateDescription")));
        var isDefault = new CheckBox { Content = _l["studio.uploadDefaults.isDefault"], IsChecked = draft.IsDefault };
        AutomationProperties.SetAutomationId(isDefault, "TemplateIsDefault");
        isDefault.Checked += (_, _) => draft.IsDefault = true;
        isDefault.Unchecked += (_, _) => draft.IsDefault = false;
        card.Children.Add(isDefault);

        // Variables
        card.Children.Add(VariableGuide());

        // Video metadata
        card.Children.Add(new TextBlock { Text = _l["studio.uploadDefaults.metadata"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        card.Children.Add(Columns(
            Field(_l["studio.uploadDefaults.titleEn"], Insertable(Entry(draft.TitleEn, t => draft.TitleEn = t, _l["studio.uploadDefaults.titlePlaceholder"], FlowDirection.LeftToRight, id: "TemplateTitleEn"))),
            Field(_l["studio.uploadDefaults.titleAr"], Insertable(Entry(draft.TitleAr, t => draft.TitleAr = t, _l["studio.uploadDefaults.titlePlaceholder"], FlowDirection.RightToLeft, id: "TemplateTitleAr")))));
        card.Children.Add(Columns(
            Field(_l["studio.uploadDefaults.descriptionEn"], TextArea(draft.DescriptionEn, FlowDirection.LeftToRight, 90, t => draft.DescriptionEn = t, "TemplateDescriptionEn")),
            Field(_l["studio.uploadDefaults.descriptionAr"], TextArea(draft.DescriptionAr, FlowDirection.RightToLeft, 90, t => draft.DescriptionAr = t, "TemplateDescriptionAr"))));
        card.Children.Add(Field(_l["studio.uploadDefaults.tags"], Entry(string.Join(", ", draft.Tags), t => draft.Tags = UploadTemplate.SplitTags(t), _l["studio.uploadDefaults.tagsPlaceholder"], id: "TemplateTags")));
        card.Children.Add(Muted(_l["studio.uploadDefaults.tagsHint"]));

        var categories = new[] { (string?)null }.Concat(StudioCatalog.Categories).ToList();
        if (draft.Category is { } current && !categories.Contains(current)) categories.Add(current);
        var category = Choice(categories.Select(c => c == null ? _l["studio.uploadDefaults.selectCategory"] : _l["studio.category." + c]), categories.IndexOf(draft.Category),
            _l["studio.uploadDefaults.category"], i => draft.Category = categories[i], "TemplateCategory");
        var visibility = Choice(UploadTemplate.Visibilities.Select(v => _l["studio.uploadDefaults.visibility." + v]), UploadTemplate.Visibilities.ToList().IndexOf(draft.Visibility),
            _l["studio.uploadDefaults.visibility"], i => draft.Visibility = UploadTemplate.Visibilities[i], "TemplateVisibility");
        var language = Choice(UploadTemplate.Languages.Select(v => _l["studio.uploadDefaults.language." + v]), UploadTemplate.Languages.ToList().IndexOf(draft.Language),
            _l["studio.uploadDefaults.language"], i => draft.Language = UploadTemplate.Languages[i], "TemplateLanguage");
        card.Children.Add(Columns(
            Field(_l["studio.uploadDefaults.category"], category),
            Field(_l["studio.uploadDefaults.visibility"], visibility),
            Field(_l["studio.uploadDefaults.language"], language)));

        _editorError = Error("");
        AutomationProperties.SetLiveSetting(_editorError, AutomationLiveSetting.Assertive);
        Ui.Status(_editorError, _uploads.EditorErrorKey is { } key ? _l[key] : null);
        _editorSave = Ui.Button(_uploads.Saving ? _l["studio.uploadDefaults.saving"] : _l["studio.uploadDefaults.save"], () => _uploads.SaveAsync(), accent: true, id: "TemplateSave");
        _editorSave.IsEnabled = !_uploads.Saving;
        card.Children.Add(Ui.PageSave(_editorSave, _editorError, Ui.Button(_l["studio.uploadDefaults.cancel"], _uploads.CancelEdit, id: "TemplateCancel")));
        _editor.Children.Add(card);
    }

    /// <summary>A title or description field the variable guide's Insert writes into (the last one focused).</summary>
    private TextBox Insertable(TextBox field)
    {
        field.GotFocus += (_, _) => _insertInto = field;
        _insertInto ??= field;
        return field;
    }

    private void Insert(string token)
    {
        if (_insertInto is not { } box) return;
        var at = Math.Min(box.SelectionStart, box.Text.Length);
        box.Text = box.Text.Substring(0, at) + token + box.Text.Substring(Math.Min(box.Text.Length, at + box.SelectionLength));
        box.SelectionStart = at + token.Length;
        box.Focus(FocusState.Programmatic);
    }

    private FrameworkElement VariableGuide()
    {
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(Muted(_l["studio.uploadDefaults.guideHelp"]));
        foreach (var group in TemplateVariable.Groups)
        {
            body.Children.Add(new TextBlock { Text = _l["studio.uploadDefaults.group." + group], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            foreach (var variable in TemplateVariable.All.Where(v => v.Group == group))
            {
                var token = new TextBlock
                {
                    Text = variable.Token, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), FlowDirection = FlowDirection.LeftToRight,
                    IsTextSelectionEnabled = true, VerticalAlignment = VerticalAlignment.Center,
                };
                var text = new StackPanel { Spacing = 2 };
                var label = Ui.Row(8);
                label.Children.Add(token);
                if (variable.RequiresInput) label.Children.Add(Pill(_l["studio.uploadDefaults.requiresInput"], "quiet"));
                text.Children.Add(label);
                text.Children.Add(Ui.Text(_l["studio.uploadDefaults.variable." + variable.Key]));
                text.Children.Add(Muted(_l.Format("studio.uploadDefaults.example", _l["studio.uploadDefaults.variable." + variable.Key + ".example"])));
                body.Children.Add(Line(text, Ui.Button(_l["studio.uploadDefaults.insert"], () => Insert(variable.Token),
                    name: _l.Format("studio.uploadDefaults.insertLabel", variable.Token), id: "TemplateInsert-" + variable.Key)));
            }
        }

        var guide = new Expander
        {
            Header = _l["studio.uploadDefaults.guide"] + "  " + _l.Plural("studio.uploadDefaults.guideCount", TemplateVariable.All.Count),
            Content = body, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(guide, "TemplateVariables");
        return guide;
    }

    private TextBox TextArea(string value, FlowDirection? direction, double height, Action<string> changed, string id)
    {
        var box = Entry(value, changed, _l[direction == null ? "studio.uploadDefaults.descriptionPlaceholder" : "studio.uploadDefaults.videoDescriptionPlaceholder"], direction, id: id);
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.MinHeight = height;
        if (direction != null) Insertable(box);
        return box;
    }

    private void RenderDanger()
    {
        _danger.Children.Clear();
        _confirmDelete = null;
        _deleteFailed = null;
        _dangerCard.Visibility = _vm.CanDelete ? Visibility.Visible : Visibility.Collapsed;
        if (!_vm.CanDelete) return;
        var title = new TextBlock
        {
            Text = _l["studio.general.danger"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            Foreground = Ui.Brush("SystemFillColorCriticalBrush"),
        };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        _danger.Children.Add(title);
        _danger.Children.Add(Ui.Text(_l["studio.general.dangerBody"], dim: true));
        if (!_vm.DeleteOpen)
        {
            var open = Ui.Button(_l["studio.general.deleteButton"], _vm.OpenDelete, id: "DeleteChannel");
            open.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            _danger.Children.Add(open);
            return;
        }

        var name = Localizer.Isolate(_vm.DeleteName);
        _danger.Children.Add(new TextBlock { Text = _l["studio.general.delete.title"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _danger.Children.Add(Ui.Text(_l.Format("studio.general.delete.body", name)));
        if (_vm.Channel?.IsMain == true)
        {
            var others = _vm.OtherChannels;
            if (others.Count > 0)
            {
                var index = Math.Max(0, others.ToList().FindIndex(c => c.Id == _vm.NewMainId));
                _danger.Children.Add(Field(_l["studio.general.delete.newMain"],
                    Choice(others.Select(c => c.Name), index, _l["studio.general.delete.newMain"], i => _vm.NewMainId = others[i].Id, "DeleteNewMain")));
                _danger.Children.Add(Muted(_l.Format("studio.general.delete.mainNote", Localizer.Isolate(others[index].Name))));
            }
            else
            {
                _danger.Children.Add(Muted(_l["studio.general.delete.onlyNote"]));
            }
        }

        var typed = Entry(_vm.DeleteTyped, text => _vm.DeleteTyped = text, max: 200, id: "DeleteTyped");
        typed.IsEnabled = !_vm.Deleting;
        typed.KeyDown += (_, e) =>
        {
            // Enter deletes once the name is typed (as on Linux and the web's dialog)
            if (e.Key != global::Windows.System.VirtualKey.Enter || !_vm.CanConfirmDelete) return;
            e.Handled = true;
            Ui.Observe(_vm.DeleteAsync(), "DeleteAsync");
        };
        _danger.Children.Add(Field(_l.Format("studio.general.delete.confirmLabel", name), typed));
        _deleteFailed = Error(_l["studio.general.delete.failed"]);
        _deleteFailed.Visibility = _vm.DeleteFailed ? Visibility.Visible : Visibility.Collapsed;
        _danger.Children.Add(_deleteFailed);

        var bar = Ui.Row(8);
        bar.HorizontalAlignment = HorizontalAlignment.Right;
        var cancel = Ui.Button(_l["studio.general.delete.cancel"], _vm.CancelDelete, id: "DeleteCancel");
        cancel.IsEnabled = !_vm.Deleting;
        bar.Children.Add(cancel);
        _confirmDelete = Ui.Button(_l[_vm.Deleting ? "studio.general.delete.deleting" : "studio.general.delete.confirm"], () => _vm.DeleteAsync(), id: "DeleteConfirm");
        _confirmDelete.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        _confirmDelete.IsEnabled = _vm.CanConfirmDelete;
        bar.Children.Add(_confirmDelete);
        _danger.Children.Add(bar);
    }

    /// <summary>Scrolls a card into view (CI frames).</summary>
    public void ScrollTo(string section)
    {
        var at = _editor.Visibility == Visibility.Visible ? Root : _cards.GetValueOrDefault(section);
        at?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
    }
}
