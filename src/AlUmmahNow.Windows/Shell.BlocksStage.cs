#if DEMO_HOOKS
using AlUmmahNow.App.Demo;

namespace AlUmmahNow.Windows;

/// <summary>What the scenes of blocked channels do.</summary>
public sealed partial class Shell : IBlocksStage
{
    public void AskBlock() => _askBlock?.Invoke();

    public void AskReport() => _askReport?.Invoke();
}
#endif
