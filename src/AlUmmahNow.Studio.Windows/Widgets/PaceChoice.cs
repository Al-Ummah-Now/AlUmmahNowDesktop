using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>"Update widgets", in Settings and on the Widgets page: one setting for all the widgets, and each place shows what the other chose.</summary>
internal static class PaceChoice
{
    private static readonly IReadOnlyList<WidgetPace> Paces = WidgetPaces.All;

    /// <summary>Settings: all the choices at once.</summary>
    public static RadioButtons Radios(WidgetCenter center, Localizer l)
    {
        var radios = new RadioButtons { ItemsSource = Paces.Select(p => WidgetFaces.NameOf(p, l)).ToList(), SelectedIndex = Paces.ToList().IndexOf(center.Pace) };
        Name(radios, l, "SettingsWidgetPace");
        radios.SelectionChanged += (_, _) => Picked(center, radios.SelectedIndex);
        Follow(radios, center, at => radios.SelectedIndex = at, () => radios.SelectedIndex);
        return radios;
    }

    public static ComboBox Box(WidgetCenter center, Localizer l)
    {
        var box = new ComboBox { ItemsSource = Paces.Select(p => WidgetFaces.NameOf(p, l)).ToList(), SelectedIndex = Paces.ToList().IndexOf(center.Pace), HorizontalAlignment = HorizontalAlignment.Stretch };
        Name(box, l, "WidgetPace");
        box.SelectionChanged += (_, _) => Picked(center, box.SelectedIndex);
        Follow(box, center, at => box.SelectedIndex = at, () => box.SelectedIndex);
        return box;
    }

    /// <summary>The line under the choice: what near real time means and takes, or when the others show their numbers.</summary>
    public static TextBlock Note(WidgetCenter center, Localizer l)
    {
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection, Foreground = LanternGlass.Res("StudioMutedBrush") };
        void Show() => note.Text = l[center.Pace == WidgetPace.NearRealTime ? "studio.widgets.pace.live.note" : "studio.widgets.pace.note"];
        Show();
        WhileLoaded(note, center, Show);
        return note;
    }

    private static void Name(DependencyObject control, Localizer l, string id)
    {
        AutomationProperties.SetName(control, l["studio.widgets.pace.title"]);
        AutomationProperties.SetAutomationId(control, id);
    }

    private static void Picked(WidgetCenter center, int index)
    {
        if (index >= 0) center.Pace = Paces[index];
    }

    private static void Follow(FrameworkElement control, WidgetCenter center, Action<int> set, Func<int> shown) => WhileLoaded(control, center, () =>
    {
        var at = Paces.ToList().IndexOf(center.Pace);
        if (shown() != at) set(at);
    });

    /// <summary>Shows it each time the widgets change, while it is on screen, and when it comes back.</summary>
    public static void WhileLoaded(FrameworkElement control, WidgetCenter center, Action show)
    {
        void Changed(object? sender, EventArgs e) => control.DispatcherQueue.TryEnqueue(() => show());
        control.Loaded += (_, _) =>
        {
            center.Changed -= Changed;
            center.Changed += Changed;
            show();
        };
        control.Unloaded += (_, _) => center.Changed -= Changed;
    }
}
