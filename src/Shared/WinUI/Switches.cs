using System;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windowing;

/// <summary>
/// A WinUI ToggleSwitch shows "On"/"Off" beside it in English whatever the app's language, unless it is given its own
/// words. Every ToggleSwitch in the Viewer, Studio and Admin gets them here (a test checks none is left with the defaults).
/// </summary>
public static class Switches
{
    /// <summary>Sets the switch's On and Off words in the UI's language («مفعّل» / «متوقف»).</summary>
    public static ToggleSwitch Labelled(this ToggleSwitch toggle, Func<string, string> text)
    {
        toggle.OnContent = text("common.on");
        toggle.OffContent = text("common.off");
        return toggle;
    }
}
