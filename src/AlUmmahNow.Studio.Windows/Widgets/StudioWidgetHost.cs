using AlUmmahNow.App.Updates;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Windowing;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>Studio's window for the widgets: shown and closed to the tray, and at the page a widget is about.</summary>
/// <param name="onAir">A broadcast from this computer is running: ending the app asks first, in the window</param>
/// <param name="closed">The window went to the tray, or came back</param>
internal sealed class StudioWidgetHost(StudioWindow window, StudioShellViewModel shell, AnalyticsViewModel analytics, Func<bool> onAir, UpdateService updates, Action<bool> closed) : IWidgetHost
{
    public void ShowWindow()
    {
        var view = window.Window.AppWindow;
        if (view.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        view.Show();
        window.Window.Activate();
        Win32.SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(window.Window));
        closed(false);
    }

    public void OpenPage(string page, string? channel, AnalyticsRangePreset? period = null, string? videoId = null, string? title = null)
    {
        ShowWindow();
        if (channel != null && shell.ActiveChannel?.Id != channel) shell.SelectChannel(shell.Channels.FirstOrDefault(c => c.Id == channel));
        if (page != StudioPages.Analytics)
        {
            window.ShowPage(page);
            return;
        }

        if (videoId == null) analytics.CloseVideo();
        var sameDays = period == null || analytics.RangePreset == period;
        if (period is { } days) analytics.RangePreset = days;
        window.ShowPage(page);
        if (videoId != null) Ui.Observe(analytics.OpenVideoAsync(videoId, title ?? ""), "OpenVideoAsync");
        // Other days are read by themselves; for the same ones the page may still have older numbers than the widget
        else if (sameDays) Ui.Observe(analytics.LoadAsync(), "LoadAsync");
    }

    /// <summary>
    /// The close button. With widgets on the desktop the window goes and the app stays for them; false ends the app, as without
    /// them. An update that waits for the app to close still gets that: the app ends, is updated, and comes back without its window.
    /// </summary>
    public bool CloseToTray(WidgetService widgets)
    {
        if (!widgets.KeepsRunning) return false;
        if (updates.Found is { Step: UpdateStep.Ready, IsBusy: false })
        {
            WidgetStart.ComeBackQuietly();
            updates.AskRestart();
            return false;
        }

        Ui.Observe(HideAsync(widgets), "close to the tray");
        return true;
    }

    private async Task HideAsync(WidgetService widgets)
    {
        // As at the app's end: a broadcast is not left running behind a closed window without asking
        if (WindowsEnd.BeforeClose is { } ask && !await ask()) return;
        window.Window.AppWindow.Hide();
        closed(true);
        widgets.WindowClosed();
    }

    public void Quit()
    {
        if (onAir()) ShowWindow();
        WindowsEnd.Close();
    }
}
