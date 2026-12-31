#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windows;

/// <summary>What the scenes of the tall player do and look at.</summary>
public sealed partial class Shell : IShortsStage
{
    public double PageOffset
    {
        get => (_shown?.Content as ScrollViewer)?.VerticalOffset ?? 0;
        set => (_shown?.Content as ScrollViewer)?.ChangeView(null, value, null, disableAnimation: true);
    }

    public bool AreShortActionsOpen => _shortActions?.Flyout?.IsOpen == true;

    public bool IsPageKept => _shown?.IsKept == true;

    public void OpenShortActions()
    {
        if (_shortActions is { } more) more.Flyout.ShowAt(more);
    }
}
#endif
