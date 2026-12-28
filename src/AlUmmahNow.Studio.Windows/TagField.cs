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
    private readonly WrapRow _tags;
    private readonly Border _frame;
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
        _box = new TextBox { Text = vm.Text };
        AutomationProperties.SetName(_box, name ?? l["studio.tags.label"]);
        AutomationProperties.SetAutomationId(_box, "TagBox");
        AutomationProperties.SetAutomationId(_problem, "TagProblem");
        _offers = new Group(l["studio.tags.offers"], l["studio.tags.addAll"], l["studio.tags.addAllOffers"], () => After(vm.AddAllOffers));
        _fromVideo = new Group(l[vm.FromVideoKey], l["studio.tags.addAll"], l[vm.AddAllFromVideoKey], () => After(vm.AddAllFromVideo));
        _suggestions = new Group(l[vm.SuggestionsKey], null, null, null);
        Bare(_box);
        _tags = new WrapRow { Rest = _box };
        _tags.Children.Add(_box);
        _frame = new Border { Child = _tags, CornerRadius = new CornerRadius(8), Background = Ui.Brush("TextControlBackground") };
        ShowFocus(false);
        _box.GotFocus += (_, _) => ShowFocus(true);
        _box.LostFocus += (_, _) => ShowFocus(false);
        // Anywhere in the frame is the box, as in any text field
        _frame.Tapped += (_, e) =>
        {
            if (e.OriginalSource == _frame || e.OriginalSource == _tags) _box.Focus(FocusState.Pointer);
        };
        foreach (var part in new FrameworkElement[] { _frame, _problem, _fromVideo.Box, _offers.Box, _suggestions.Box }) Children.Add(part);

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
#if DEMO_HOOKS
            // CI's dialogs with tags: down to what is offered, once it is there
            if (AlUmmahNow.Studio.Demo.TagScenes.IsDialog(AlUmmahNow.App.Demo.DemoHooks.Scene))
            {
                var down = DispatcherQueue.CreateTimer();
                down.Interval = TimeSpan.FromMilliseconds(150);
                down.IsRepeating = true;
                down.Tick += (_, _) =>
                {
                    if (!IsLoaded) down.Stop();
                    if (!IsLoaded || ActualHeight <= 0 || !AlUmmahNow.Studio.Demo.TagScenes.DialogOk(_vm, AlUmmahNow.App.Demo.DemoHooks.Scene)) return;
                    // Asked once more after the layout has the found tags, then the frame may be taken
                    StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 1, AnimationDesired = false });
                    if (++_sceneTurns < 3) return;
                    down.Stop();
                    DialogTagsShown = true;
                };
                down.Start();
            }
#endif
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

#if DEMO_HOOKS
    private int _sceneTurns;

    /// <summary>CI's dialogs with tags: what is offered is there, and scrolled to.</summary>
    public static bool DialogTagsShown { get; private set; }
#endif

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Draw(quiet: false);

    /// <summary>No look of its own: the frame around the chips is the field.</summary>
    private static void Bare(TextBox box)
    {
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = clear;
            box.Resources["TextControlBorderBrush" + state] = clear;
        }

        box.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        box.Background = clear;
        box.BorderThickness = new Thickness(0);
        box.MinWidth = 0;
        box.MinHeight = 32;
        box.Padding = new Thickness(6, 6, 4, 4);
        // It starts beside the last chip in the page's direction, whatever language is typed
        box.TextReadingOrder = TextReadingOrder.UseFlowDirection;
        box.TextAlignment = TextAlignment.Start;
    }

    private void ShowFocus(bool isFocused)
    {
        _frame.BorderBrush = LanternGlass.Res(isFocused ? "StudioLinkBrush" : "StudioEdgeBrush");
        _frame.BorderThickness = new Thickness(isFocused ? 2 : 1);
        _frame.Padding = new Thickness(isFocused ? 5 : 6);
    }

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
            _vm.Enter();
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
        if (!_vm.Tags.SequenceEqual(_drawn))
        {
            _drawn = _vm.Tags;
            // The box stays where it is, last: it keeps the keyboard and what is typed in it
            while (_tags.Children.Count > 1) _tags.Children.RemoveAt(0);
            for (var i = 0; i < _drawn.Count; i++) _tags.Children.Insert(i, Tag(_drawn[i]));
        }

        _box.PlaceholderText = _drawn.Count > 0 ? "" : _l["studio.tags.placeholder"];
        _suggestions.Name(_l[_vm.SuggestionsKey]);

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

    /// <summary>A tag on the item, with its remove button at the end of the app's direction, whatever the tag's is.</summary>
    private Border Tag(string tag)
    {
        var chip = Row(tag, "", new Thickness(12, 0, 0, 0));
        chip.Children.Add(End(Close(TagFieldText.RemoveName(_l, tag), () => After(() => _vm.Remove(tag))), 2));
        var border = Frame(chip);
        border.Background = LanternGlass.Res("StudioSelectedBrush");
        ToolTipService.SetToolTip(border, tag);
        return border;
    }

    /// <summary>A tag that can be added: a plus, the tag, and × where it can be dismissed.</summary>
    private Border Offered(string tag, string language, string tip, string name, Action add, bool canDismiss)
    {
        var words = Row(tag, language, new Thickness(6, 0, 0, 0));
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
        return Frame(chip);
    }

    // Half the height of a chip
    private const double Radius = 16;

    private static Border Frame(Grid chip) => new()
    {
        Child = chip,
        CornerRadius = new CornerRadius(Radius),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
        Background = LanternGlass.Res("StudioCardBrush"),
        MinHeight = 32,
    };

    /// <summary>The tag, cut with "…" where the row ends, then its language. Only the tag has its own direction.</summary>
    private static Grid Row(string tag, string language, Thickness margin)
    {
        var row = new Grid { ColumnSpacing = 0 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock { Text = tag, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        // The space around it is the row's: a margin on what runs the other way would change sides
        var own = new Border { Child = text, FlowDirection = TagRules.IsRightToLeft(tag) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        row.Children.Add(new Border { Child = own, Margin = margin });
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
        private readonly TextBlock _title;
        private readonly HyperlinkButton? _all;
        private IReadOnlyList<string>? _drawn;

        public Group(string title, string? all, string? allName, Action? addAll)
        {
            var head = Ui.Row(10);
            head.MinHeight = 28;
            _title = new TextBlock { Text = title, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
            head.Children.Add(_title);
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

        public void Name(string title) => _title.Text = title;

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
