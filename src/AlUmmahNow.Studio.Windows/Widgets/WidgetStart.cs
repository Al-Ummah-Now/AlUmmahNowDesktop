using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Studio.Widgets;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>How this run of the app began, as far as the widgets matter: with its window, or for them alone.</summary>
internal static class WidgetStart
{
    /// <summary>Longer than an update takes; what was left by a run that never came back is not taken for this one's.</summary>
    private static readonly TimeSpan QuietFor = TimeSpan.FromMinutes(10);

    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsStudioFolder);

    /// <summary>What is on the desktop. A demo never touches this computer's own: it has a file of its own, or none.</summary>
    public static string? BoardPath => DemoHooks.Demo || DemoHooks.SimulateUploads ? DemoHooks.WidgetBoard : Path.Combine(Folder, "widgets.json");

    private static string QuietPath => (BoardPath ?? Path.Combine(Folder, "widgets.json")) + ".quiet";

    private static bool AsksForWidgets => Environment.GetCommandLineArgs().Contains(StartWithWindows.Argument);

    /// <summary>
    /// Another copy has the widgets: started by a person it comes forward, started with Windows it is there already. Or the app
    /// was started for widgets that are not there any more.
    /// </summary>
    public static bool IsHandled()
    {
        if (AsksForWidgets) return WidgetOwner.IsTaken || BoardPath is { } path && WidgetBoard.Load(path).Widgets.Count == 0;
        return WidgetOwner.OpenOther();
    }

    /// <summary>The next start, after an update that waited for the window to close, brings the widgets back and not the window.</summary>
    public static void ComeBackQuietly()
    {
        try
        {
            File.WriteAllText(QuietPath, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The window opens
        }
    }

    /// <summary>Whether this run leaves the window closed. Once: the mark is taken away.</summary>
    public static bool TakeQuiet()
    {
        try
        {
            var mark = new FileInfo(QuietPath);
            if (mark.Exists)
            {
                var recent = DateTime.UtcNow - mark.LastWriteTimeUtc < QuietFor;
                mark.Delete();
                if (recent) return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // As without a mark
        }

        return AsksForWidgets;
    }
}
