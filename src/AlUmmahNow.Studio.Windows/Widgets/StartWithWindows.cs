using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using Microsoft.Win32;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>
/// "Start with Windows": the account's own Run key, off until the person turns it on. It starts the app with
/// <see cref="Argument"/>, which shows the widgets and leaves the main window closed. Windows' own Startup apps page can turn
/// the same entry off, and that is respected here.
/// </summary>
internal static class StartWithWindows
{
    public const string Argument = "--widgets";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Name = AppBrand.WindowsStudioFolder;

    /// <summary>A Store package has its own way to start with Windows, declared in its manifest; this one is for the other builds.</summary>
#if AUN_STORE
    public static bool Available => false;
#else
    public static bool Available => true;
#endif

    public static bool On
    {
        get
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(Run);
                if (run?.GetValue(Name) is not string) return false;
                using var approved = Registry.CurrentUser.OpenSubKey(Approved);
                // An odd first byte: turned off in Windows' own list
                return approved?.GetValue(Name) is not byte[] { Length: > 0 } bytes || (bytes[0] & 1) == 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }
    }

    /// <summary>False: Windows did not take it (a managed computer).</summary>
    public static bool Set(bool on)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(Run);
            if (!on) run.DeleteValue(Name, throwOnMissingValue: false);
            else if (Environment.ProcessPath is { } program) run.SetValue(Name, $"\"{program}\" {Argument}");
            using var approved = Registry.CurrentUser.OpenSubKey(Approved, writable: true);
            approved?.DeleteValue(Name, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.For("widgets").Warn("start with Windows could not be changed: " + ex.GetType().Name);
            return false;
        }
    }

    /// <summary>The app is being uninstalled: nothing of it starts any more.</summary>
    public static void Forget()
    {
        Set(false);
    }
}
