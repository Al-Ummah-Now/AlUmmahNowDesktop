#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Windows;

/// <summary>What the scenes of the tall player do and look at.</summary>
public sealed partial class Shell : IShortsStage
{
    public double PageOffset
    {
        get => (_shown?.Content as ScrollViewer)?.VerticalOffset ?? 0;
        set => (_shown?.Content as ScrollViewer)?.ChangeView(null, value, null, disableAnimation: true);
    }

    public double RowOffset
    {
        get => Row(_shown?.Content)?.HorizontalOffset ?? 0;
        set => Row(_shown?.Content)?.ChangeView(value, null, null, disableAnimation: true);
    }

    public double RowTop => _shown?.Content is { } page && Row(page) is { } row ? row.TransformToVisual(page).TransformPoint(default).Y : 0;

    public IMediaPlayer Player => _player;

    public Task AskLiveAsync() => RefreshLiveAsync();

    /// <summary>The one list on the page that goes sideways.</summary>
    private static ScrollViewer? Row(DependencyObject? inside)
    {
        if (inside is ScrollViewer { VerticalScrollMode: ScrollMode.Disabled } row) return row;
        for (var i = 0; inside != null && i < VisualTreeHelper.GetChildrenCount(inside); i++)
            if (Row(VisualTreeHelper.GetChild(inside, i)) is { } found) return found;
        return null;
    }

    public bool AreShortCommentsOpen => _shortComments?.Flyout?.IsOpen == true;

    public void OpenShortComments()
    {
        if (_shortComments is { IsLoaded: true } comments) comments.Flyout.ShowAt(comments);
    }

    public bool AreShortActionsOpen => _shortActions?.Flyout?.IsOpen == true;

    public bool IsPageKept => _shown?.IsKept == true;

    public void OpenShortActions()
    {
        if (_shortActions is { IsLoaded: true } more) more.Flyout.ShowAt(more);
    }
}
#endif
