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
    // The caller starts the work on the UI thread. Only fault reporting can run off that thread.
    public static void Observe(Task task, string operation) => _ = ObserveAsync(task, operation);

    private static async Task ObserveAsync(Task task, string operation)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (task.IsCanceled)
        {
            // The operation was canceled.
        }
        catch (Exception ex)
        {
            CrashLog.Capture(ex);
            Log.For("studio").Error(operation, ex);
        }
    }

    public static void LoadBitmap(BitmapImage image, Func<Stream> open, string operation) =>
        Observe(LoadBitmapAsync(image, open), operation);

    private static async Task LoadBitmapAsync(BitmapImage image, Func<Stream> open)
    {
        using var input = open();
        using var stream = input.AsRandomAccessStream();
        await image.SetSourceAsync(stream);
    }

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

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

    /// <summary>
    /// Share, as the web's ShareLinkButton: copies the short link <paramref name="link"/> gives (null: nothing happens)
    /// and says "Link copied" on the button for 2.5 seconds, also to screen readers.
    /// </summary>
    public static Button ShareButton(AlUmmahNow.App.I18n.Localizer l, Func<string?> link, string? name = null, string? id = null)
    {
        var b = Button(l["studio.share"], () => { }, name: name, id: id);
        // Held by the click handler, so it lives as long as the button (a timer only a local holds can be collected).
        Microsoft.UI.Dispatching.DispatcherQueueTimer? reset = null;
        b.Click += (_, _) =>
        {
            if (link() is not { } url) return;
            Copy(url);
            b.Content = l["studio.share.copied"];
            var peer = FrameworkElementAutomationPeer.FromElement(b) ?? FrameworkElementAutomationPeer.CreatePeerForElement(b);
            peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, l["studio.share.copied"], "share");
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

    /// <summary>Copies <paramref name="url"/> to the clipboard.</summary>
    public static void Copy(string url)
    {
        var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(url);
        global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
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

    public static StackPanel Row(double spacing = 8) => new() { Orientation = Orientation.Horizontal, Spacing = spacing };
}
