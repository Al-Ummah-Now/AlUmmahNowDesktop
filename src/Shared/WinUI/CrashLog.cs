using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Updates;

namespace AlUmmahNow.Updates.Views;

/// <summary>
/// A crash leaves a readable report on the person's machine: <c>%LOCALAPPDATA%\&lt;app&gt;\logs\crash.log</c>, which is always
/// writable (the working folder of a Start-menu shortcut may be Program Files). Writing it never throws.
/// </summary>
internal static class CrashLog
{
    private static string? _path;
    private static DesktopCrashReports? _reports;

    public static string? Path => _path;

    /// <param name="dataFolder">The app's folder under %LOCALAPPDATA%, or a full path.</param>
    /// <param name="language">The report's language before one is chosen.</param>
    public static void Start(string product, string dataFolder, string language = "ar")
    {
        var root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), dataFolder);
        _path = System.IO.Path.Combine(root, "logs", "crash.log");
        _reports = DesktopCrashReports.Start(product, UpdateText.VersionOf(typeof(CrashLog).Assembly),
            root, System.IO.Path.Combine(root, "settings.json"), language);
        // Any thread, before or after the window: the last word of a process that ends
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("unhandled" + (e.IsTerminating ? " (ending)" : ""), e.ExceptionObject?.ToString());
    }

    public static void Capture(Exception exception) => _reports?.Capture(exception);

    public static void Observe(Task? task, string operation)
    {
        if (task == null) return;
        _ = TaskObservation.Observe(task, fault =>
        {
            Capture(fault);
            Log.For("task").Error(operation, fault);
        });
    }

    public static void Write(string what, string? detail)
    {
        if (_path is not { } path) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var version = typeof(CrashLog).Assembly.GetName().Version;
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {version} {what}{Environment.NewLine}{LogScrubber.Scrub(detail)}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Nowhere left to say it
        }
    }
}
