using AlUmmahNow.CoreBridge.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Updates.Views;

internal static class DialogAvailability
{
    private const int Closed = unchecked((int)0x80000013);
    private const int ContentDialogAlreadyOpen = unchecked((int)0x80000019);

    public static async Task<bool> WasShownAsync(ContentDialog dialog, XamlRoot? root)
    {
        var opened = false;
        void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args) => opened = true;
        dialog.Opened += OnOpened;
        try
        {
            await ShowAsync(dialog, root);
            return opened;
        }
        finally
        {
            dialog.Opened -= OnOpened;
        }
    }

    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, XamlRoot? root)
    {
        try
        {
            if (root?.Content == null)
            {
                Log.For("dialog").Warn("could not show dialog without an attached root");
                return ContentDialogResult.None;
            }
            dialog.XamlRoot = root;
            return await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is ArgumentException or ObjectDisposedException || ex.HResult is Closed or ContentDialogAlreadyOpen)
        {
            // WinUI rejects a detached root or a second dialog on the same root.
            Log.For("dialog").Warn("could not show dialog", ex);
            return ContentDialogResult.None;
        }
    }
}
