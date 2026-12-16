using AlUmmahNow.CoreBridge.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Updates.Views;

internal static class DialogAvailability
{
    private const int ContentDialogAlreadyOpen = unchecked((int)0x80000019);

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
        catch (Exception ex) when (ex is ArgumentException || ex.HResult == ContentDialogAlreadyOpen)
        {
            // WinUI rejects a detached root or a second dialog on the same root.
            Log.For("dialog").Warn("could not show dialog", ex);
            return ContentDialogResult.None;
        }
    }
}
