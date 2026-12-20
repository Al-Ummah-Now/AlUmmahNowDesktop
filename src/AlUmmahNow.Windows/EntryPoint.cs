namespace AlUmmahNow.Windows;

public static class EntryPoint
{
    [STAThread]
    private static void Main() => AlUmmahNow.Updates.Views.AppStart.Run(CoreBridge.AppBrand.Name, CoreBridge.AppBrand.ShortName, CoreBridge.AppBrand.WindowsViewerFolder, () => new App());
}
