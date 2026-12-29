using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The channels named on a video, as web Studio's Collaborators field: a search, then each channel with its state, who sees
/// the analytics, and the order viewers see. Nothing is sent before the page's own Save.
/// </summary>
internal sealed class CollaboratorsField
{
    private readonly Localizer _l;
    private readonly CollaboratorsViewModel _vm;
    private readonly Func<XamlRoot?> _root;
    private readonly bool _narrow;
    private readonly TextBlock _count = Ui.Text("", dim: true);
    private readonly TextBox _search = new();
    private readonly StackPanel _found = new() { Spacing = 4 };
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private bool _forKids;
    private bool _pending;
    private string? _said;
    // The control to put the keyboard on again once the rows are drawn anew
    private string? _focus;

    /// <param name="narrow">A form's narrow column: a channel's state goes under its name.</param>
    public CollaboratorsField(Localizer l, CollaboratorsViewModel vm, Func<XamlRoot?> root, bool narrow = false)
    {
        _l = l;
        _vm = vm;
        _root = root;
        _narrow = narrow;
        AutomationProperties.SetAutomationId(Root, "CollaboratorsField");
        var head = Columns(8, 0, 1);
        head.Children.Add(Ui.Heading(l["studio.collab.field"]));
        _count.VerticalAlignment = VerticalAlignment.Bottom;
        _count.HorizontalAlignment = HorizontalAlignment.Right;
        Put(head, _count, 1);
        Root.Children.Add(head);
        Root.Children.Add(Ui.Text(l["studio.collab.fieldHelp"], dim: true));
        _search.PlaceholderText = l["studio.collab.search"];
        AutomationProperties.SetName(_search, l["studio.collab.search"]);
        AutomationProperties.SetAutomationId(_search, "CollaboratorSearch");
        _search.TextChanged += (_, _) => Ui.Observe(_vm.FindAsync(_search.Text), "find a channel");
        Root.Children.Add(_search);
        Root.Children.Add(_found);
        Root.Children.Add(_rows);
        _vm.PropertyChanged += (_, _) => Redraw();
        Render();
    }

    public StackPanel Root { get; } = new() { Spacing = 8 };

    /// <summary>Viewers of a video made for kids see the names without links.</summary>
    public bool ForKids
    {
        set
        {
            if (_forKids == value) return;
            _forKids = value;
            Redraw();
        }
    }

    /// <summary>Types in the search (CI frames).</summary>
    public void Type(string text) => _search.Text = text;

    /// <summary>Columns of a line: a star width, or 0 for as wide as what is in it.</summary>
    internal static Grid Columns(double spacing, params double[] widths)
    {
        var grid = new Grid { ColumnSpacing = spacing };
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? GridLength.Auto : new GridLength(width, GridUnitType.Star) });
        return grid;
    }

    internal static void Put(Grid grid, FrameworkElement element, int column)
    {
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private void Redraw()
    {
        if (_pending) return;
        _pending = true;
        Root.DispatcherQueue.TryEnqueue(() =>
        {
            _pending = false;
            Render();
        });
    }

    private void Render()
    {
        Root.Visibility = _vm.Phase == CollaboratorsPhase.Hidden ? Visibility.Collapsed : Visibility.Visible;
        var ready = _vm.Phase == CollaboratorsPhase.Ready;
        Ui.Status(_count, ready ? _l.Format("studio.collab.count", _vm.Used, _vm.Limit) : null);
        _search.Visibility = ready && !_vm.IsFull ? Visibility.Visible : Visibility.Collapsed;
        RenderFound(ready);
        // The control the keyboard is on stays the one it is on
        if (_root() is { } root && FocusManager.GetFocusedElement(root) is FrameworkElement focused && AutomationProperties.GetAutomationId(focused) is { Length: > 0 } id
            && id.StartsWith("Collaborator-", StringComparison.Ordinal)) _focus = id;
        _rows.Children.Clear();
        if (_vm.Phase == CollaboratorsPhase.Loading) _rows.Children.Add(Ui.Text(_l["studio.edit.loading"], dim: true));
        if (_vm.Phase == CollaboratorsPhase.Failed)
        {
            _rows.Children.Add(Ui.Text(_l["studio.collab.loadFailed"]));
            _rows.Children.Add(Ui.Button(_l["studio.shell.retry"], () => _vm.LoadAsync(), id: "CollaboratorsRetry"));
        }

        if (!ready) return;
        if (_vm.ErrorKey is { } error)
        {
            var said = Ui.Text(_l[error]);
            said.Foreground = LanternGlass.Res("StudioDangerBrush");
            AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
            AutomationProperties.SetAutomationId(said, "CollaboratorsError");
            _rows.Children.Add(said);
        }

        foreach (var row in _vm.Rows) _rows.Children.Add(Row(row));
        if (_said is { } copied) _rows.Children.Add(Ui.Text(copied, dim: true));
        if (_vm.Rows.Count > 1) _rows.Children.Add(Ui.Text(_l["studio.collab.orderHelp"], dim: true));
        if (_forKids && _vm.Rows.Count > 0) _rows.Children.Add(Ui.Text(_l["studio.collab.fieldKids"], dim: true));
    }

    private void RenderFound(bool ready)
    {
        _found.Children.Clear();
        if (ready && _vm.IsFull) _found.Children.Add(Ui.Text(_l.Format("studio.collab.limitReached", _vm.Limit)));
        var note = _vm.Search switch
        {
            CollaboratorSearch.Searching => "studio.edit.loading",
            CollaboratorSearch.Failed => "studio.collab.searchFailed",
            CollaboratorSearch.Found when _vm.Found.Count == 0 => "studio.collab.nobodyFound",
            _ => null,
        };
        if (note != null)
        {
            var says = Ui.Text(_l[note], dim: true);
            AutomationProperties.SetLiveSetting(says, AutomationLiveSetting.Polite);
            _found.Children.Add(says);
        }

        if (_vm.Found.Count > 0)
        {
            var list = new StackPanel();
            AutomationProperties.SetName(list, _l["studio.collab.searchList"]);
            foreach (var channel in _vm.Found) list.Children.Add(Found(channel));
            _found.Children.Add(Framed(list));
        }

        _found.Visibility = _found.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Border Framed(UIElement content) => new()
    {
        Child = content,
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
        Padding = new Thickness(10, 8, 10, 8),
    };

    private Button Found(CollaborationChannel channel)
    {
        var added = _vm.IsAdded(channel);
        var row = Columns(12, 1, 0);
        row.Children.Add(Identity(_l, channel, faded: added));
        FrameworkElement end = added ? Ui.Text(_l["studio.collab.alreadyAdded"], dim: true) : new FontIcon { Glyph = "\uE710", FontSize = 14 };
        end.VerticalAlignment = VerticalAlignment.Center;
        Put(row, end, 1);
        var button = new Button
        {
            Content = row,
            IsEnabled = !added,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
        };
        AutomationProperties.SetName(button, _l.Join(CollaborationWords.Name(_l, channel), added ? _l["studio.collab.alreadyAdded"] : null));
        AutomationProperties.SetAutomationId(button, "CollaboratorFound-" + channel.Id);
        button.Click += (_, _) =>
        {
            _vm.Add(channel);
            _search.Text = "";
            _search.Focus(FocusState.Programmatic);
        };
        return button;
    }

    /// <summary>A channel's picture, name and handle.</summary>
    public static FrameworkElement Identity(Localizer l, CollaborationChannel channel, bool faded = false)
    {
        var name = CollaborationWords.Name(l, channel);
        var row = Columns(12, 0, 1);
        var picture = Picture(name, channel.AvatarUrl, 40);
        if (faded) picture.Dim(0.6);
        row.Children.Add(picture);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var label = Ui.Clamp(new TextBlock { Text = Localizer.Isolate(name), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        ToolTipService.SetToolTip(label, name);
        text.Children.Add(label);
        if (channel.Handle is { Length: > 0 } handle)
        {
            var at = OneLine(Ui.Text(Localizer.Handle(handle), dim: true));
            at.FontSize = 12;
            text.Children.Add(at);
        }

        Put(row, text, 1);
        return row;
    }

    private static TextBlock OneLine(TextBlock text)
    {
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return text;
    }

    /// <summary>A channel's round picture, its letter under it until the picture is there.</summary>
    public static FrameworkElement Picture(string name, string? url, double size)
    {
        var picture = LanternGlass.Avatar(AlUmmahNow.App.Identity.Initials.For(name), url, size, person: false);
        picture.VerticalAlignment = VerticalAlignment.Center;
        return picture;
    }

    private Border Row(CollaboratorRow row)
    {
        var name = CollaborationWords.Name(_l, row.Channel);
        var box = new StackPanel { Spacing = 6 };
        var line = Columns(10, 0, 1, 0, 0);
        line.Children.Add(Handle(row, name));
        Put(line, Identity(_l, row.Channel, faded: !row.HoldsPlace), 1);
        var state = State(row, name);
        if (!_narrow) Put(line, state, 2);
        Put(line, More(row, name), 3);
        box.Children.Add(line);
        if (_narrow)
        {
            state.HorizontalAlignment = HorizontalAlignment.Left;
            state.Margin = new Thickness(Inset, 0, 0, 0);
            box.Children.Add(state);
        }

        if (row.HelpKey is { } help)
        {
            var label = Ui.Text(_l[help], dim: true);
            if (row.State == CollaboratorState.Refused) label.Foreground = LanternGlass.Res("StudioDangerBrush");
            label.Margin = new Thickness(Inset, 0, 0, 0);
            box.Children.Add(label);
        }

        var framed = Framed(box);
        framed.AllowDrop = true;
        framed.DragOver += (_, e) =>
        {
            if (e.DataView.Properties.ContainsKey(Dragged)) e.AcceptedOperation = DataPackageOperation.Move;
        };
        framed.Drop += (_, e) =>
        {
            if (e.DataView.Properties.TryGetValue(Dragged, out var id) && id is string from) _vm.MoveOnto(from, row.Id);
        };
        return framed;
    }

    private const string Dragged = "AlUmmahNow.Collaborator";

    /// <summary>Where the names begin: after the handle and the picture.</summary>
    private const double Inset = 24 + 10 + 40 + 12;

    /// <summary>Drags the row by mouse; the arrow keys move it too, and so does its menu.</summary>
    private FrameworkElement Handle(CollaboratorRow row, string name)
    {
        // Six dots, as the web's
        var dots = new Grid { ColumnSpacing = 4, RowSpacing = 4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 2; i++) dots.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (var i = 0; i < 3; i++) dots.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < 6; i++)
        {
            var dot = new Border { Width = 3, Height = 3, CornerRadius = new CornerRadius(1.5), Background = LanternGlass.Res("StudioMutedBrush") };
            Grid.SetColumn(dot, i % 2);
            Grid.SetRow(dot, i / 2);
            dots.Children.Add(dot);
        }

        var handle = new Button
        {
            Content = dots, Width = 24, Height = 40, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, CanDrag = true,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        var said = _l.Format("studio.collab.dragToReorder", Localizer.Isolate(name));
        Named(handle, said, "Collaborator-handle-" + row.Id);
        handle.DragStarting += (_, e) =>
        {
            e.Data.Properties[Dragged] = row.Id;
            e.Data.RequestedOperation = DataPackageOperation.Move;
        };
        handle.KeyDown += (_, e) =>
        {
            var step = e.Key switch { VirtualKey.Up => -1, VirtualKey.Down => 1, _ => 0 };
            if (step == 0 || !_vm.CanMove(row.Id, step)) return;
            e.Handled = true;
            _vm.Move(row.Id, step);
        };
        return handle;
    }

    /// <summary>A control of a row: its name, and the keyboard back on it when it was before the rows were drawn anew.</summary>
    private void Named(Control control, string name, string id)
    {
        AutomationProperties.SetName(control, name);
        AutomationProperties.SetAutomationId(control, id);
        ToolTipService.SetToolTip(control, name);
        if (_focus != id) return;
        _focus = null;
        control.Loaded += (_, _) => control.Focus(FocusState.Programmatic);
    }

    private StackPanel State(CollaboratorRow row, string name)
    {
        var box = Ui.Row(12);
        box.VerticalAlignment = VerticalAlignment.Center;
        box.Children.Add(Chip(_l, row.State, row.StateKey));
        if (row.HoldsPlace)
        {
            // Beside the state, and under it where the column is narrow
            var analytics = _narrow ? Ui.Row(12) : box;
            var label = Ui.Text(_l["studio.collab.analytics"], dim: true);
            label.VerticalAlignment = VerticalAlignment.Center;
            analytics.Children.Add(label);
            // The label beside it says what it is, and its place on or off
            var share = new ToggleSwitch { IsOn = row.Analytics, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }.Labelled(k => _l[k]);
            Named(share, _l.Join(_l["studio.collab.shareAnalytics"], Localizer.Isolate(name)), "Collaborator-analytics-" + row.Id);
            share.Toggled += (_, _) => _vm.SetAnalytics(row.Id, share.IsOn);
            analytics.Children.Add(share);
            if (!_narrow) return box;
            var lines = new StackPanel { Spacing = 2 };
            lines.Children.Add(box);
            lines.Children.Add(analytics);
            return lines;
        }

        var text = _l[row.CanInviteAgain ? "studio.collab.inviteAgain" : "studio.collab.remove"];
        var button = Ui.Button(text, () =>
        {
            if (row.CanInviteAgain) _vm.InviteAgain(row.Id);
            else _vm.Remove(row.Id);
        }, name: _l.Join(text, Localizer.Isolate(name)), id: "Collaborator-act-" + row.Id);
        button.IsEnabled = !row.CanInviteAgain || !_vm.IsFull;
        box.Children.Add(button);
        return box;
    }

    /// <summary>The state as an icon and a word, never by colour alone.</summary>
    private static Border Chip(Localizer l, CollaboratorState state, string key)
    {
        var (glyph, tone) = state switch
        {
            CollaboratorState.Accepted => ("\uE73E", "good"),
            CollaboratorState.Waiting => ("\uE823", "busy"),
            CollaboratorState.New => ("\uE724", "quiet"),
            CollaboratorState.Refused => ("\uE711", "bad"),
            CollaboratorState.Expired => ("\uE823", "quiet"),
            _ => ("\uE711", "quiet"),
        };
        var pill = Ui.Pill(l[key], tone);
        var label = (TextBlock)pill.Child;
        pill.Child = null;
        var words = Ui.Row(5);
        words.Children.Add(new FontIcon { Glyph = glyph, FontSize = 11, Foreground = label.Foreground });
        words.Children.Add(label);
        pill.Child = words;
        return pill;
    }

    private Button More(CollaboratorRow row, string name)
    {
        // Into the page from the button's outer edge: WinUI does not mirror the edge in Arabic
        var menu = new MenuFlyout { Placement = _l.IsRtl ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Add(string key, Action run, bool danger = false, bool can = true)
        {
            var item = new MenuFlyoutItem { Text = _l[key], IsEnabled = can };
            if (danger) item.Foreground = LanternGlass.Res("StudioDangerBrush");
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        Add("studio.collab.moveUp", () => _vm.Move(row.Id, -1), can: _vm.CanMove(row.Id, -1));
        Add("studio.collab.moveDown", () => _vm.Move(row.Id, 1), can: _vm.CanMove(row.Id, 1));
        if (row is { State: CollaboratorState.Waiting, Link: { } link })
        {
            Add("studio.collab.copyLink", () =>
            {
                if (!Ui.Copy(link)) return;
                _said = _l["studio.collab.copied"];
                Ui.Announce(_search, _said);
                Redraw();
            });
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        Add(row.State == CollaboratorState.Waiting ? "studio.collab.cancelInvite" : "studio.collab.remove", () => Ui.Observe(RemoveAsync(row, name), "remove a collaborator"), danger: true);
        var more = new Button { Content = new FontIcon { Glyph = "\uE712", FontSize = 14 }, Flyout = menu, VerticalAlignment = VerticalAlignment.Center };
        Named(more, _l.Format("studio.collab.options", Localizer.Isolate(name)), "Collaborator-more-" + row.Id);
        return more;
    }

    /// <summary>Only a channel viewers already see is asked about; the rest is undone by adding it again.</summary>
    private async Task RemoveAsync(CollaboratorRow row, string name)
    {
        if (row.IsShown && (_root() is not { } root || !await Confirm.AskAsync(root, _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                _l.Format("studio.collab.removeTitle", Localizer.Isolate(name)), _l["studio.collab.removeBody"], _l["studio.collab.remove"], _l["common.cancel"]))) return;
        _vm.Remove(row.Id);
    }
}
