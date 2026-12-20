namespace AlUmmahNow.Studio.WindowsApp;

public static class EntryPoint
{
    [STAThread]
    private static void Main() => AlUmmahNow.Updates.Views.AppStart.Run(CoreBridge.AppBrand.Name + " Studio", "Studio", CoreBridge.AppBrand.WindowsStudioFolder, () => new App());
}
