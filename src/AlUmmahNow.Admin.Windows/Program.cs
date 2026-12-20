using AlUmmahNow.Admin.Brands;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace AlUmmahNow.Admin.WindowsApp;

/// <summary>
/// One running Admin per user: a second launch (the browser handing back
/// alummahnow-admin://auth/callback, a toast button) is redirected to the first and exits.
/// </summary>
public static class Program
{
    /// <summary>The brands, and the one that was open last.</summary>
    internal static AdminBrands OpenBrands() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AdminApp.DataFolder), AdminBrands.Offered);

    [STAThread]
    private static int Main(string[] args)
    {
        CrashLog.Start(AdminApp.Name, OpenBrands().Folder, "en");
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var current = AppInstance.FindOrRegisterForKey(AdminApp.InstanceKey);
        if (!current.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            current.RedirectActivationToAsync(activation).AsTask().GetAwaiter().GetResult();
            return 0;
        }

        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App(current);
        });
        return 0;
    }
}
