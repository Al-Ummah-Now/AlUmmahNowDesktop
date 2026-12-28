using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Tags;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Every form's tag field: the tags as chips, the box the next one is typed in, and what is offered under it. The box is made
/// once and kept, and a group is drawn again only when it changed, so typing and the keyboard's place are never lost.
/// </summary>
internal sealed partial class TagField : StackPanel
{
    /// <summary>
    /// Leaving the field adds what is typed a moment later: a new row of chips must not move the button being pressed from
    /// under the pointer.
    /// </summary>
    private static readonly TimeSpan CommitAfterLeaving = TimeSpan.FromMilliseconds(300);

    private readonly Localizer _l;
    private readonly TagFieldViewModel _vm;
    private readonly TextBox _box;
    private readonly WrapRow _tags = new();
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush"), Visibility = Visibility.Collapsed };
    private readonly Group _offers;
    private readonly Group _fromVideo;
    private readonly Group _suggestions;
    private readonly DispatcherQueueTimer _left;
    private IReadOnlyList<string> _drawn = Array.Empty<string>();
    private bool _shown;

    public TagField(Localizer l, TagFieldViewModel vm, string? name = null)
    {
        _l = l;
        _vm = vm;
        Spacing = 8;
        AutomationProperties.SetAutomationId(this, "TagField");
        _box = new TextBox { PlaceholderText = l["studio.tags.placeholder"], Text = vm.Text };
        AutomationProperties.SetName(_box, name ?? l["studio.tags.label"]);
        AutomationProperties.SetAutomationId(_box, "TagBox");
        AutomationProperties.SetAutomationId(_problem, "TagProblem");
        _offers = new Group(l["studio.tags.offers"], l["studio.tags.addAll"], l["studio.tags.addAllOffers"], () => After(vm.AddAllOffers));
        _fromVideo = new Group(l["studio.tags.fromVideo"], l["studio.tags.addAll"], l["studio.tags.addAllFromVideo"], () => After(vm.AddAllFromVideo));
        _suggestions = new Group(l["studio.tags.suggestions"], null, null, null);
        foreach (var part in new FrameworkElement[] { _tags, _box, _problem, _offers.Box, _fromVideo.Box, _suggestions.Box }) Children.Add(part);

        _box.TextChanged += (_, _) =>
        {
            if (_box.Text != _vm.Text) _vm.Type(_box.Text);
        };
        _box.Paste += OnPaste;
        _box.PreviewKeyDown += OnKey;
        _left = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _left.Interval = CommitAfterLeaving;
        _left.IsRepeating = false;
        _left.Tick += (_, _) => _vm.Commit();
        LosingFocus += (_, e) =>
        {
            if (!IsInside(e.NewFocusedElement)) _left.Start();
        };
        GettingFocus += (_, _) => _left.Stop();
        Loaded += (_, _) =>
        {
            if (_shown) return;
            _shown = true;
            _vm.PropertyChanged += OnChanged;
            _vm.Show();
            Draw(quiet: true);
        };
        Unloaded += (_, _) =>
        {
            if (!_shown) return;
            _shown = false;
            _left.Stop();
            _vm.PropertyChanged -= OnChanged;
            _vm.Hide();
        };
        Draw(quiet: true);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Draw(quiet: false);

    /// <summary>The box takes one line and would drop what is after a line break, so the clipboard is read here.</summary>
    private void OnPaste(object sender, TextControlPasteEventArgs e)
    {
        e.Handled = true;
        Ui.Observe(PasteAsync(), "paste tags");
    }

    private async Task PasteAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text)) _vm.Paste(await content.GetTextAsync(), _box.SelectionStart, _box.SelectionLength);
        }
        catch (Exception ex)
        {
            // Another app holds the clipboard: the person can paste again
            Log.For("studio").Warn($"The clipboard refused: {ex.HResult:X8}");
        }
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Enter && _box.Text.Trim().Length > 0)
        {
            // Not the dialog's own button
            e.Handled = true;
            _vm.Commit();
        }
        else if (e.Key == global::Windows.System.VirtualKey.Back && _box.Text.Length == 0 && !e.KeyStatus.WasKeyDown)
        {
            e.Handled = true;
            _vm.RemoveLast();
        }
    }

    private bool IsInside(DependencyObject? element)
    {
        for (; element != null; element = VisualTreeHelper.GetParent(element))
            if (element == this) return true;
        return false;
    }

    /// <summary>A pressed chip goes away: the keyboard goes back to the box.</summary>
    private void After(Action act)
    {
        act();
        _box.Focus(FocusState.Programmatic);
    }

    private void Draw(bool quiet)
    {
        if (_box.Text != _vm.Text)
        {
            _box.Text = _vm.Text;
            _box.SelectionStart = _box.Text.Length;
        }

        var problem = _vm.ProblemKey is { } key ? _l[key] : null;
        var isNewProblem = problem != null && problem != _problem.Text;
        Ui.Status(_problem, problem);
        var added = _vm.Tags.Except(_drawn).ToList();
        if (_tags.Children.Count == 0 || !_vm.Tags.SequenceEqual(_drawn))
        {
            _drawn = _vm.Tags;
            _tags.Children.Clear();
            foreach (var tag in _drawn) _tags.Children.Add(Tag(tag));
            _tags.Visibility = _drawn.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        _offers.Draw(_vm.Offers.Select(o => o.Counterpart).ToList(), false, null, () => _vm.Offers.Select(o => Offered(o.Counterpart, TagFieldText.OfferLanguage(_l, o),
            TagFieldText.About(_l, o), TagFieldText.AddName(_l, o), () => _vm.Add(o), canDismiss: true)));
        _fromVideo.Draw(_vm.FromVideo.Select(s => s.Tag + s.Source).ToList(), _vm.IsFinding, _l["studio.tags.finding"], () => _vm.FromVideo.Select(s => Offered(s.Tag, "",
            TagFieldText.About(_l, s), TagFieldText.AddName(_l, s), () => _vm.Add(s), canDismiss: true)));
        _suggestions.Draw(_vm.Suggestions.Select(s => s.Tag).ToList(), false, null, () => _vm.Suggestions.Select(s => Offered(s.Tag, "",
            TagFieldText.About(_l, s), TagFieldText.AddName(_l, s), () => _vm.Add(s), canDismiss: false)));
        if (quiet) return;
        if (isNewProblem) LiveSay.Say(_box, problem!, important: true);
        else if (added.Count > 0) LiveSay.Say(_box, TagFieldText.Added(_l, added));
    }

    /// <summary>A tag on the item, with its remove button at its own end.</summary>
    private Border Tag(string tag)
    {
        var chip = Row(tag, "", out var text);
        text.Margin = new Thickness(12, 0, 0, 0);
        chip.Children.Add(End(Close(TagFieldText.RemoveName(_l, tag), () => After(() => _vm.Remove(tag))), 2));
        var border = Frame(chip, tag);
        border.Background = LanternGlass.Res("StudioSelectedBrush");
        ToolTipService.SetToolTip(border, tag);
        return border;
    }

    /// <summary>A tag that can be added: a plus, the tag, and × where it can be dismissed.</summary>
    private Border Offered(string tag, string language, string tip, string name, Action add, bool canDismiss)
    {
        var words = Row(tag, language, out var text);
        text.Margin = new Thickness(6, 0, 0, 0);
        words.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
        foreach (var child in words.Children.Cast<FrameworkElement>()) Grid.SetColumn(child, Grid.GetColumn(child) + 1);
        words.Children.Add(new FontIcon { Glyph = "\uE710", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = LanternGlass.Res("StudioLinkBrush") });
        var button = new Button
        {
            Content = words,
            Padding = new Thickness(12, 4, canDismiss ? 6 : 12, 4),
            MinHeight = 32,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            CornerRadius = new CornerRadius(Radius),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, tip);
        button.Click += (_, _) => After(add);
        var chip = new Grid();
        chip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chip.Children.Add(button);
        if (canDismiss) chip.Children.Add(End(Close(TagFieldText.DismissName(_l, tag), () => After(() => _vm.Dismiss(tag))), 1));
        return Frame(chip, tag);
    }

    // Half the height of a chip
    private const double Radius = 16;

    private static Border Frame(Grid chip, string tag) => new()
    {
        Child = chip,
        FlowDirection = TagRules.IsRightToLeft(tag) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        CornerRadius = new CornerRadius(Radius),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
        Background = LanternGlass.Res("StudioCardBrush"),
        MinHeight = 32,
    };

    /// <summary>The tag, cut with "…" where the row ends, then its language.</summary>
    private static Grid Row(string tag, string language, out TextBlock text)
    {
        var row = new Grid { ColumnSpacing = 0 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        text = new TextBlock { Text = tag, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(text);
        if (language.Length > 0)
        {
            var named = new TextBlock { Text = language, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
            Grid.SetColumn(named, 1);
            row.Children.Add(named);
        }

        return row;
    }

    private static T End<T>(T element, int column) where T : FrameworkElement
    {
        Grid.SetColumn(element, column);
        return element;
    }

    private static Button Close(string name, Action click)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            CornerRadius = new CornerRadius(15),
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Offered tags under one heading, with "Add all" for two or more. Nothing to offer: nothing is shown.</summary>
    private sealed class Group
    {
        private readonly WrapRow _chips = new();
        private readonly TextBlock _finding = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
        private readonly HyperlinkButton? _all;
        private IReadOnlyList<string>? _drawn;

        public Group(string title, string? all, string? allName, Action? addAll)
        {
            var head = Ui.Row(10);
            head.MinHeight = 28;
            head.Children.Add(new TextBlock { Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("TextFillColorSecondaryBrush") });
            if (all != null)
            {
                _all = new HyperlinkButton { Content = all, Padding = new Thickness(6, 2, 6, 2), FontSize = 12 };
                AutomationProperties.SetName(_all, allName);
                _all.Click += (_, _) => addAll!();
                head.Children.Add(_all);
            }

            head.Children.Add(_finding);
            Box.Children.Add(head);
            Box.Children.Add(_chips);
        }

        public StackPanel Box { get; } = new() { Spacing = 4 };

        public void Draw(IReadOnlyList<string> keys, bool isFinding, string? finding, Func<IEnumerable<UIElement>> chips)
        {
            if (_drawn == null || !keys.SequenceEqual(_drawn))
            {
                _drawn = keys;
                _chips.Children.Clear();
                foreach (var chip in chips()) _chips.Children.Add(chip);
            }

            Ui.Status(_finding, isFinding ? finding : null);
            _chips.Visibility = keys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_all != null) _all.Visibility = keys.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            Box.Visibility = keys.Count > 0 || isFinding ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
