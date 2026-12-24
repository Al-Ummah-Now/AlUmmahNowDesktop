using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Localizer = AlUmmahNow.App.I18n.Localizer;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// One choice between ways to do something: a label, a button for each way with a mark on the chosen one, and a line that
/// says what the chosen one means.
/// </summary>
internal sealed class LiveChoice
{
    private readonly List<(ToggleButton Button, FontIcon Mark, string Text)> _options = [];
    private readonly TextBlock _help = new() { Foreground = LanternGlass.Res("StudioMutedBrush"), TextWrapping = TextWrapping.Wrap };
    private readonly string _label;

    /// <param name="shown">Shows the page's choice again: a toggle button turns itself off when it is pressed twice.</param>
    public LiveChoice(string label, Action shown, params (string Text, string Id, Action Choose)[] options)
    {
        _label = label;
        Root.Children.Add(new TextBlock { Text = label, Foreground = LanternGlass.Res("StudioTextBrush"), TextWrapping = TextWrapping.Wrap });
        var row = new WrapRow();
        foreach (var (text, id, choose) in options)
        {
            var mark = new FontIcon { FontSize = 14 };
            var content = Ui.Row();
            content.Children.Add(mark);
            content.Children.Add(new TextBlock { Text = text });
            var button = new ToggleButton { Content = content };
            AutomationProperties.SetName(button, text);
            AutomationProperties.SetAutomationId(button, id);
            AutomationProperties.SetPositionInSet(button, _options.Count + 1);
            AutomationProperties.SetSizeOfSet(button, options.Length);
            button.Click += (_, _) => { choose(); shown(); };
            _options.Add((button, mark, text));
            row.Children.Add(button);
        }

        Root.Children.Add(row);
        Root.Children.Add(_help);
    }

    public StackPanel Root { get; } = new() { Spacing = 6 };

    public Control Chosen => _options.First(o => o.Button.IsChecked == true).Button;

    public void Show(int chosen, string? help, bool enabled = true)
    {
        for (var i = 0; i < _options.Count; i++)
        {
            var (button, mark, _) = _options[i];
            button.IsChecked = i == chosen;
            button.IsEnabled = enabled;
            mark.Glyph = i == chosen ? "\uECCB" : "\uECCA"; // A radio button's mark, on and off
            AutomationProperties.SetFullDescription(button, i == chosen && help != null ? _label + "\n" + help : _label);
        }

        Ui.Status(_help, help);
    }
}

/// <summary>
/// A message beside what caused it. A new one comes into view and is said once to a screen reader; the same one drawn
/// again does neither.
/// </summary>
internal sealed class LiveLine
{
    private readonly Func<bool> _open;
    private object? _said;
    private DispatcherQueueTimer? _steady;

    /// <param name="open">Whether the Live page is the one on screen.</param>
    public LiveLine(Func<bool> open) { _open = open; Text.Visibility = Visibility.Collapsed; }

    public TextBlock Text { get; } = new() { TextWrapping = TextWrapping.Wrap };

    /// <param name="what">What the message is; the same text said again after a retry is a new one.</param>
    public void Show(string? text, bool error, object? what = null, bool follow = true)
    {
        Ui.Status(Text, text);
        Text.Foreground = LanternGlass.Res(error ? "StudioDangerBrush" : "StudioLinkBrush");
        if (string.IsNullOrEmpty(text)) { _said = null; return; }
        if (Equals(_said, what ?? text)) return;
        _said = what ?? text;
        if (!_open()) return;
        if (follow) ShowWhenSteady(_said);

        LiveSay.Say(Text, text, error);
    }

    /// <summary>Scrolls to the message once the layout has made room for it and options that slide open have stopped moving it.</summary>
    private void ShowWhenSteady(object said)
    {
        _steady?.Stop();
        var timer = _steady = Text.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(40);
        var before = double.NaN;
        int still = 0, tries = 0;
        timer.Tick += (t, _) =>
        {
            if (!Equals(_said, said) || !_open()) { t.Stop(); return; }
            // Its place in the page, which scrolling does not change
            if (++tries < 40 && still < 2)
            {
                var page = Page();
                var at = page != null && Text.ActualHeight > 0 ? Text.TransformToVisual(page).TransformPoint(default).Y : double.NaN;
                still = Math.Abs(at - before) < 0.5 ? still + 1 : 0;
                before = at;
                return;
            }

            t.Stop();
            // With room around it, so that it does not lie on the window's edge
            if (Text.IsLoaded) Text.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = false,
                TargetRect = new global::Windows.Foundation.Rect(0, -24, Text.ActualWidth, Text.ActualHeight + 48),
            });
        };
        timer.Start();
    }

    /// <summary>What the page scrolls, while the message is on it.</summary>
    private UIElement? Page()
    {
        if (!Text.IsLoaded) return null;
        for (DependencyObject? up = Text; up != null; up = VisualTreeHelper.GetParent(up))
            if (up is ScrollViewer scroller) return scroller.Content as UIElement;
        return null;
    }
}

internal static class LiveSay
{
    public static void Say(FrameworkElement from, string text, bool important = false) =>
        (FrameworkElementAutomationPeer.FromElement(from) ?? FrameworkElementAutomationPeer.CreatePeerForElement(from))?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            important ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.MostRecent, text, "live");
}

/// <summary>
/// A copy button that answers on itself for two seconds: a tick and "Copied", or that the clipboard refused. It keeps its
/// width and the keyboard focus.
/// </summary>
internal sealed class LiveCopy
{
    private readonly FrameworkElement[] _answers;
    private readonly string[] _texts;
    private readonly Func<bool> _copy;
    private DispatcherQueueTimer? _reset;

    /// <param name="text">What the button says before it is pressed; "Copy" when null.</param>
    public LiveCopy(Localizer l, Func<bool> copy, string name, string? id = null, string? text = null)
    {
        _copy = copy;
        _texts = [text ?? l["studio.live.copy"], l["studio.live.copied"], l["studio.live.copyRefused"]];
        var copied = Ui.Row(6);
        copied.HorizontalAlignment = HorizontalAlignment.Center;
        copied.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 14 });
        copied.Children.Add(new TextBlock { Text = _texts[1] });
        _answers = [Line(_texts[0]), copied, Line(_texts[2])];
        // All three take their room, so the button is as wide as the widest from the start
        var content = new Grid();
        foreach (var answer in _answers) content.Children.Add(answer);
        // The button is read by its name and says its answer; the unseen texts are not read as if they were on it
        foreach (var part in _answers.Concat(copied.Children.OfType<FrameworkElement>())) AutomationProperties.SetAccessibilityView(part, AccessibilityView.Raw);
        Button = new Button { Content = content };
        AutomationProperties.SetName(Button, name);
        if (id != null) AutomationProperties.SetAutomationId(Button, id);
        Button.Click += (_, _) => Copy();
        Show(0);
#if DEMO_HOOKS
        if (DemoAnswer is { } answered) Stay(refused: answered == "refused");
#endif

        static TextBlock Line(string text) => new() { Text = text, HorizontalAlignment = HorizontalAlignment.Center };
    }

    public Button Button { get; }

    public void Copy()
    {
        var answer = _copy() ? 1 : 2;
        Show(answer);
        LiveSay.Say(Button, _texts[answer], answer == 2);
        if (_reset == null)
        {
            _reset = Button.DispatcherQueue.CreateTimer();
            _reset.Interval = TimeSpan.FromSeconds(2);
            _reset.IsRepeating = false;
            _reset.Tick += (_, _) => Show(0);
        }

        _reset.Stop();
        _reset.Start();
    }

#if DEMO_HOOKS
    /// <summary>CI: every copy button shows this answer from the start: "copied" or "refused".</summary>
    private static readonly string? DemoAnswer = Environment.GetEnvironmentVariable("AUN_COPY_ANSWER") is { Length: > 0 } answer ? answer : null;

    /// <summary>CI: the answer, for as long as the picture takes.</summary>
    public void Stay(bool refused) => Show(refused ? 2 : 1);
#endif

    private void Show(int answer)
    {
        for (var i = 0; i < _answers.Length; i++) _answers[i].Opacity = i == answer ? 1 : 0;
    }
}
