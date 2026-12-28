using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>Small builders shared by the Studio pages. Colours are theme brushes, so light, dark and high contrast apply.</summary>
internal static class Ui
{
    // Start the work on the caller's UI thread; only fault reporting can run off it.
    public static void Observe(Task? task, string operation) => CrashLog.Observe(task, operation);

    public static void Observe(Func<Task> start, string operation) => Observe(start(), operation);

    public static void LoadBitmap(BitmapImage image, Func<Stream> open, string operation) =>
        Observe(LoadBitmapAsync(image, open), operation);

    private static async Task LoadBitmapAsync(BitmapImage image, Func<Stream> open)
    {
        using var input = open();
        using var stream = input.AsRandomAccessStream();
        await image.SetSourceAsync(stream);
    }

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>A state in a rounded label. <paramref name="tone"/>: good, bad, busy or quiet.</summary>
    public static Border Pill(string text, string tone, string? id = null)
    {
        var brush = Brush(tone switch
        {
            "good" => "SystemFillColorSuccessBrush",
            "bad" => "SystemFillColorCriticalBrush",
            "busy" => "SystemFillColorCautionBrush",
            _ => "TextFillColorSecondaryBrush",
        });
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = brush };
        if (id != null) AutomationProperties.SetAutomationId(label, id);
        return new Border
        {
            Child = label,
            // Half the height: WinUI scales a larger radius down on each side alone, which draws an oval
            Padding = new Thickness(10, 2, 10, 2), CornerRadius = new CornerRadius(PillRadius), BorderThickness = new Thickness(1), BorderBrush = brush,
            Background = LanternGlass.Res("StudioSelectedBrush"), VerticalAlignment = VerticalAlignment.Center,
        };
    }

    public const double PillRadius = 11;

    public static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

    public static TextBlock Text(string text, bool dim = false)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (dim) t.Foreground = Brush("TextFillColorSecondaryBrush");
        return t;
    }

    /// <summary>
    /// A box whose text runs one way in either language (an address, a title in Arabic) hands that direction down to its
    /// label. The label belongs to the page: it starts where the page's other labels do.
    /// </summary>
    public static TextBox PageLabel(TextBox box, bool rtl)
    {
        if (box.Header is not string label) return box;
        box.Header = new TextBlock { Text = label, FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, TextWrapping = TextWrapping.Wrap };
        if (string.IsNullOrEmpty(AutomationProperties.GetName(box))) AutomationProperties.SetName(box, label);
        return box;
    }

    /// <summary>
    /// The code font for what is typed in a box. A box hands its font down to its label, so the label is given the
    /// interface's own font again; the box keeps the label as its name for screen readers.
    /// </summary>
    public static void CodeFont(TextBox box)
    {
        box.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        if (box.Header is string label)
        {
            box.Header = new TextBlock { Text = label };
            if (string.IsNullOrEmpty(AutomationProperties.GetName(box))) AutomationProperties.SetName(box, label);
        }

        if (box.Header is TextBlock text) text.FontFamily = (FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"];
    }

    /// <summary>A video's title in a list or a dialog: up to <paramref name="lines"/> lines, then an ellipsis (titles have no short limit).</summary>
    public static TextBlock Clamp(TextBlock text, int lines = 2)
    {
        text.TextWrapping = TextWrapping.Wrap;
        text.MaxLines = lines;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return text;
    }

    /// <summary>The message under a title's field while it is over the cap; hidden otherwise.</summary>
    public static TextBlock TitleProblem(AlUmmahNow.App.I18n.Localizer l, string? title)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush") };
        AutomationProperties.SetAutomationId(text, "TitleTooLong");
        Status(text, AlUmmahNow.Studio.Videos.VideoTitleText.Problem(l, title));
        return text;
    }

    /// <summary>A raised panel: card fill, card stroke, rounded corners.</summary>
    public static StackPanel Card(double spacing = 6)
    {
        return new StackPanel
        {
            Spacing = spacing,
            Padding = new Thickness(16, 12, 16, 12),
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
        };
    }

    /// <summary>
    /// A text button. <paramref name="name"/> replaces its text for screen readers (a fuller label);
    /// <paramref name="id"/> is the UI Automation id CI finds it by.
    /// </summary>
    public static Button Button(string text, Action click, bool accent = false, string? name = null, string? id = null)
    {
        var b = new Button { Content = text };
        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (name != null) AutomationProperties.SetName(b, name);
        if (id != null) AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Button(string text, Func<Task> click, bool accent = false, string? name = null, string? id = null) =>
        Button(text, () => Observe(click(), id ?? "Studio button action"), accent, name, id);

    /// <summary>
    /// Share, as the web's ShareLinkButton: copies the short link <paramref name="link"/> gives (null: nothing happens)
    /// and says "Link copied" on the button for 2.5 seconds, or that the clipboard refused, also to screen readers.
    /// </summary>
    public static Button ShareButton(AlUmmahNow.App.I18n.Localizer l, Func<string?> link, string? name = null, string? id = null)
    {
        var b = Button(l["studio.share"], () => { }, name: name, id: id);
        // Held by the click handler, so it lives as long as the button (a timer only a local holds can be collected).
        Microsoft.UI.Dispatching.DispatcherQueueTimer? reset = null;
        b.Click += (_, _) =>
        {
            if (link() is not { } url) return;
            var answer = l[Copy(url) ? "studio.share.copied" : "studio.share.refused"];
            b.Content = answer;
            var peer = FrameworkElementAutomationPeer.FromElement(b) ?? FrameworkElementAutomationPeer.CreatePeerForElement(b);
            peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, answer, "share");
            if (reset == null)
            {
                reset = b.DispatcherQueue.CreateTimer();
                reset.Interval = TimeSpan.FromMilliseconds(2500);
                reset.IsRepeating = false;
                reset.Tick += (timer, _) =>
                {
                    timer.Stop();
                    b.Content = l["studio.share"];
                };
            }

            reset.Stop();
            reset.Start();
        };
        return b;
    }

    /// <summary>Says something new on the page to a screen reader.</summary>
    public static void Announce(UIElement from, string text) =>
        (FrameworkElementAutomationPeer.FromElement(from) ?? FrameworkElementAutomationPeer.CreatePeerForElement(from))
            ?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, text, "studio");

    /// <summary>Copies <paramref name="text"/>; false when the clipboard refused, as it does while another app holds it.</summary>
    public static bool Copy(string text)
    {
        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            return true;
        }
        catch (Exception ex)
        {
            Log.For("studio").Warn($"The clipboard refused: {ex.HResult:X8}");
            return false;
        }
    }

    /// <summary>A message bar, collapsed until it has something to say (a closed bar would still take a stack slot).</summary>
    public static InfoBar Bar(InfoBarSeverity severity) => new() { Severity = severity, IsClosable = false, IsOpen = false, Visibility = Visibility.Collapsed };

    public static void Show(InfoBar bar, string? message)
    {
        bar.Message = message ?? "";
        bar.IsOpen = !string.IsNullOrEmpty(message);
        bar.Visibility = bar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Sets a status line and collapses it when empty, so empty lines leave no gap.</summary>
    public static void Status(TextBlock text, string? value)
    {
        text.Text = value ?? "";
        text.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// A page's content in the middle, never wider than <paramref name="width"/>. WinUI places a stretched panel with a
    /// MaxWidth by its content's own width and draws it at full width, so a page of short texts ran past the window's edge.
    /// </summary>
    public static Grid Centred(FrameworkElement content, double width)
    {
        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10000, GridUnitType.Star), MaxWidth = width });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(content, 1);
        middle.Children.Add(content);
        return middle;
    }

    /// <summary>
    /// The row that ends a page or tab: how the last save went, the other buttons, then Save. Nothing goes below it, and
    /// a page has one (SaveEndsPageTests).
    /// </summary>
    public static Grid PageSave(Button save, FrameworkElement? status = null, params FrameworkElement[] before)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (status != null)
        {
            status.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(status);
        }

        var buttons = Row();
        buttons.VerticalAlignment = VerticalAlignment.Center;
        foreach (var button in before) buttons.Children.Add(button);
        buttons.Children.Add(save);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        return row;
    }

    /// <summary>
    /// Keeps the bar that ends a long page at the bottom of what is on screen until the page's end is reached, so Save is
    /// always at hand. It is opaque: the page scrolls under it.
    /// </summary>
    public static Border EndBar(UIElement content)
    {
        var bar = new Border
        {
            Child = content,
            Background = LanternGlass.Res("StudioPageBrush"),
            BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 10, 0, 10),
        };
        var shift = new TranslateTransform();
        bar.RenderTransform = shift;
        Canvas.SetZIndex(bar, 10);
        ScrollViewer? scroller = null;
        void Place()
        {
            if (scroller == null || !bar.IsLoaded || VisualTreeHelper.GetParent(bar) is not UIElement parent) return;
            // Where the layout put it: ActualOffset leaves the shift out
            var top = parent.TransformToVisual(scroller).TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y + bar.ActualOffset.Y;
            var y = Math.Min(0, scroller.ViewportHeight - top - bar.ActualHeight);
            if (Math.Abs(y - shift.Y) > 0.5) shift.Y = y;
        }

        void Scrolled(object? sender, ScrollViewerViewChangedEventArgs e) => Place();
        bar.Loaded += (_, _) =>
        {
            DependencyObject? up = bar;
            while (up is not (null or ScrollViewer)) up = VisualTreeHelper.GetParent(up);
            if (scroller != null) scroller.ViewChanged -= Scrolled;
            scroller = up as ScrollViewer;
            if (scroller != null) scroller.ViewChanged += Scrolled;
            Place();
        };
        bar.Unloaded += (_, _) =>
        {
            if (scroller != null) scroller.ViewChanged -= Scrolled;
            scroller = null;
        };
        bar.LayoutUpdated += (_, _) => Place();
        return bar;
    }

    public static StackPanel Row(double spacing = 8) => new() { Orientation = Orientation.Horizontal, Spacing = spacing };
}
