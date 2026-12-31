#if DEMO_HOOKS
using AlUmmahNow.App.Demo;

namespace AlUmmahNow.Linux;

/// <summary>What the scenes of the tall player do and look at.</summary>
public sealed partial class MainWindow : IShortsStage
{
    public double PageOffset
    {
        get => _shown is { } shown ? OffsetOf(shown.Content)?.GetValue() ?? 0 : 0;
        set
        {
            if (_shown is { } shown) OffsetOf(shown.Content)?.SetValue(value);
        }
    }

    public bool AreShortActionsOpen => _shortActions?.GetVisible() == true;

    public bool IsPageKept => _shown?.IsKept == true;

    public void OpenShortActions() => _shortActions?.Popup();
}
#endif
