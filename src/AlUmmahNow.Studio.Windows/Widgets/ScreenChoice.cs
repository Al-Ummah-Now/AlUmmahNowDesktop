using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>
/// "Screen" on the Widgets page: which monitor the widgets are on. A picture of the monitors as they stand, numbered, and the same
/// as a list of choices. With one monitor there is nothing to choose, and it is not there.
/// </summary>
internal sealed class ScreenChoice
{
    // Under this the list goes below the picture
    private const double Beside = 640;
    private const double PictureWidth = 320, PictureHeight = 170;
    private readonly WidgetCenter _center;
    private readonly Localizer _l;
    private readonly List<(string? Id, RadioButton Button)> _choices = [];
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly Canvas _picture = new() { Width = PictureWidth, Height = PictureHeight };
    private readonly TextBlock _note;
    private string? _listed, _drawn;

    /// <summary>What is set here is what is chosen already.</summary>
    private bool _showing;

    public ScreenChoice(WidgetCenter center, Localizer l, TextBlock heading, Func<string, TextBlock> muted)
    {
        (_center, _l) = (center, l);
        // For the pointer only: the choices beside it say the same in words
        AutomationProperties.SetAccessibilityView(_picture, AccessibilityView.Raw);
        // Not mirrored: the monitors themselves are not
        var picture = new Border
        {
            Child = _picture, Padding = new Thickness(14), CornerRadius = new CornerRadius(12), Background = LanternGlass.Res("StudioPageBrush"), FlowDirection = FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left,
        };
        var numbers = Ui.Button(l["studio.widgets.screen.numbers"], () => ScreenNumbers.Show(_center.Scene.Screens, _l), id: "WidgetsShowNumbers");
        numbers.HorizontalAlignment = HorizontalAlignment.Left;
        var words = new StackPanel { Spacing = 12, Children = { _list, numbers } };
        var parts = new Grid { ColumnSpacing = 28, RowSpacing = 14, Children = { picture, words } };
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        parts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        parts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        parts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(words, 1);
        parts.SizeChanged += (_, e) =>
        {
            var beside = e.NewSize.Width >= Beside;
            Grid.SetColumn(words, beside ? 1 : 0);
            Grid.SetRow(words, beside ? 0 : 1);
            Grid.SetColumnSpan(words, beside ? 1 : 2);
            parts.RowSpacing = beside ? 0 : 14;
        };

        _note = muted("");
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_note, "WidgetsScreenNote");
        Root = LanternGlass.Card(new StackPanel { Spacing = 14, Children = { new StackPanel { Spacing = 2, Children = { heading, muted(l["studio.widgets.screen.hint"]) } }, parts, _note } });

        // A monitor may come or go before there is a widget whose window would hear of it
        var look = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        look.Tick += (_, _) => _center.LookAtScreens();
        Root.Loaded += (_, _) => look.Start();
        Root.Unloaded += (_, _) => look.Stop();
    }

    public FrameworkElement Root { get; }

    public void Show(WidgetScene scene)
    {
        Root.Visibility = scene.Screens.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (scene.Screens.Count < 2) return;
        List(scene);
        var chosen = scene.ScreenAway ? scene.Screen : WidgetScreens.Find(scene.Screen, scene.Screens)?.Id;
        _showing = true;
        foreach (var (id, button) in _choices) if (id == chosen) button.IsChecked = true;
        _showing = false;
        Draw(scene.Screens, WidgetScreens.Chosen(scene.Screen, scene.Screens));
        var note = WidgetScreenWords.Note(scene, _l);
        _note.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        if (_note.Text != (note ?? "")) _note.Text = note ?? "";
    }

    private void List(WidgetScene scene)
    {
        // Made anew only for other monitors: a choice that has the keyboard keeps it
        var listed = string.Join(';', scene.Screens) + (scene.ScreenAway ? scene.Screen : null);
        if (listed == _listed) return;
        _listed = listed;
        var focused = Root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is RadioButton held && _choices.Any(c => c.Button == held);
        _choices.Clear();
        _list.Children.Clear();
        Add(null, _l["studio.widgets.screen.main"], _l["studio.widgets.screen.main.about"], "main");
        foreach (var screen in scene.Screens) Add(screen.Id, WidgetScreenWords.Numbered(screen, _l), WidgetScreenWords.About(screen, _l), "" + screen.Number);
        if (scene.ScreenAway) Add(scene.Screen, scene.ScreenName is { Length: > 0 } name ? name : _l["studio.widgets.screen.yours"], _l["studio.widgets.screen.notConnected"], "away");
        if (focused) Root.DispatcherQueue.TryEnqueue(() => _choices.FirstOrDefault(c => c.Button.IsChecked == true).Button?.Focus(FocusState.Programmatic));
    }

    private void Add(string? id, string name, string about, string automation)
    {
        var button = new RadioButton
        {
            GroupName = "widgets-screen",
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = about, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection, Foreground = LanternGlass.Res("StudioMutedBrush") },
                },
            },
        };
        AutomationProperties.SetName(button, name + (_l.IsRtl ? "، " : ", ") + about);
        AutomationProperties.SetAutomationId(button, "WidgetsScreen_" + automation);
        button.Checked += (_, _) =>
        {
            if (!_showing) _center.ChooseScreen(id);
        };
        _choices.Add((id, button));
        _list.Children.Add(button);
    }

    /// <param name="target">Where the widgets are now: the chosen one, or the main one while that is away</param>
    private void Draw(IReadOnlyList<ScreenArea> screens, ScreenArea target)
    {
        var drawn = string.Join(';', screens) + "|" + target.Id;
        if (drawn == _drawn) return;
        _drawn = drawn;
        _picture.Children.Clear();
        // Real monitors touch each other; a little less than their size leaves a line between them
        const double apart = 2;
        foreach (var (screen, x, y, width, height) in WidgetScreens.Picture(screens, PictureWidth, PictureHeight))
        {
            var here = screen == target;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            words.Children.Add(new TextBlock { Text = _l.Plain(screen.Number), FontSize = Math.Clamp(height * 0.34, 14, 34), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            if (screen.Primary && height > 64 && width > 64)
                words.Children.Add(new TextBlock { Text = _l["studio.widgets.screen.isMain"], Foreground = LanternGlass.Res("StudioMutedBrush"), HorizontalAlignment = HorizontalAlignment.Center });
            var tile = new Border
            {
                Width = Math.Max(1, width - 2 * apart), Height = Math.Max(1, height - 2 * apart), CornerRadius = new CornerRadius(6), Child = words,
                Background = LanternGlass.Res(here ? "StudioPickedCardBrush" : "StudioCardBrush"), BorderThickness = new Thickness(here ? 3 : 1), BorderBrush = LanternGlass.Res(here ? "StudioPickedEdgeBrush" : "StudioEdgeStrongBrush"),
            };
            ToolTipService.SetToolTip(tile, WidgetScreenWords.Named(screen, _l));
            tile.Tapped += (_, _) =>
            {
                if (_choices.FirstOrDefault(c => c.Id == screen.Id).Button is { } button) button.IsChecked = true;
            };
            Canvas.SetLeft(tile, x + apart);
            Canvas.SetTop(tile, y + apart);
            _picture.Children.Add(tile);
        }
    }
}
