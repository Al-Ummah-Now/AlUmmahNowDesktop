using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// A box that takes its direction from what is typed has none while it is empty, and WinUI then puts the caret at the
/// left, also in Arabic. While it is empty such a box follows its own flow direction; with text it follows the text again.
/// Watches the focus, so it covers every page, the dialogs, and the box inside an AutoSuggestBox.
/// </summary>
internal static class EmptyBoxDirection
{
    private static readonly ConditionalWeakTable<TextBox, Detected> Known = new();

    public static void Start() => FocusManager.GotFocus += (_, e) =>
    {
        if (e.NewFocusedElement is TextBox box) Follow(box);
    };

    private static void Follow(TextBox box)
    {
        if (Known.TryGetValue(box, out _)) return;
        var detected = new Detected(
            box.TextReadingOrder == TextReadingOrder.DetectFromContent,
            box.TextAlignment == TextAlignment.DetectFromContent);
        Known.Add(box, detected);
        if (!detected.Order && !detected.Alignment) return;
        Set(box, detected);
        box.TextChanged += (_, _) => Set(box, detected);
    }

    private static void Set(TextBox box, Detected detected)
    {
        var empty = box.Text.Length == 0;
        var order = empty ? TextReadingOrder.UseFlowDirection : TextReadingOrder.DetectFromContent;
        var alignment = empty ? TextAlignment.Start : TextAlignment.DetectFromContent;
        if (detected.Order && box.TextReadingOrder != order) box.TextReadingOrder = order;
        if (detected.Alignment && box.TextAlignment != alignment) box.TextAlignment = alignment;
    }

    private sealed record Detected(bool Order, bool Alignment);
}
