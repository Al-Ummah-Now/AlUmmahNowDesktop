using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// In-app confirmation (ContentDialog), never an OS message box, in Lantern Glass. For a destructive
/// action Cancel is the default button, so Enter and Escape both cancel and Narrator lands on Cancel
/// first, and the action is red; otherwise the action is the gold default.
/// </summary>
public static class Confirm
{
    public static async Task<bool> AskAsync(XamlRoot root, FlowDirection direction, string title, string body, string confirmLabel, string cancelLabel, bool destructive = true)
    {
        var dialog = new ContentDialog
        {
            FlowDirection = direction,
            Title = title,
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = confirmLabel,
            CloseButtonText = cancelLabel,
            DefaultButton = ContentDialogButton.Close,
        };
        return await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive), root) == ContentDialogResult.Primary;
    }

    /// <summary>A message with one button.</summary>
    public static async Task TellAsync(XamlRoot root, FlowDirection direction, string title, string body, string closeLabel)
    {
        var dialog = new ContentDialog
        {
            FlowDirection = direction,
            Title = title,
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = closeLabel,
            DefaultButton = ContentDialogButton.Close,
        };
        await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false), root);
    }
}

/// <summary>Confirmations asked by view models by i18n key: "&lt;key&gt;.heading", "&lt;key&gt;" (body) and "&lt;key&gt;.ok".</summary>
public static class ConfirmKeys
{
    public static Func<string, object[], Task<bool>> For(Func<XamlRoot?> root, AlUmmahNow.App.I18n.Localizer l) => async (key, args) =>
    {
        if (root() is not { } r) return false;
        var text = AlUmmahNow.Studio.Shell.ConfirmText.Of(l, key, args);
        return await Confirm.AskAsync(r, l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, text.Heading, text.Body, text.Ok, text.Cancel);
    };
}
