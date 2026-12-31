#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Media;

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

    public double RowOffset
    {
        get => Row(_shown?.Content)?.GetHadjustment() is not { } at ? 0
            : _localizer.IsRtl ? at.GetUpper() - at.GetPageSize() - at.GetValue() : at.GetValue();
        set
        {
            if (Row(_shown?.Content)?.GetHadjustment() is { } at) at.SetValue(_localizer.IsRtl ? at.GetUpper() - at.GetPageSize() - value : value);
        }
    }

    public double RowTop => _shown?.Content is { } page && Row(page) is { } row && row.ComputeBounds(page, out var place) ? place.GetY() : 0;

    public IMediaPlayer Player => _player;

    public Task AskLiveAsync() => RefreshLiveAsync();

    /// <summary>The one list on the page that goes sideways.</summary>
    private static Gtk.ScrolledWindow? Row(Gtk.Widget? inside)
    {
        if (inside is Gtk.ScrolledWindow { HscrollbarPolicy: Gtk.PolicyType.External } row) return row;
        for (var child = inside?.GetFirstChild(); child != null; child = child.GetNextSibling())
            if (Row(child) is { } found) return found;
        return null;
    }

    public bool AreShortCommentsOpen => _shortComments?.GetVisible() == true;

    public void OpenShortComments() => _shortComments?.Popup();

    public bool AreShortActionsOpen => _shortActions?.GetVisible() == true;

    public bool IsPageKept => _shown?.IsKept == true;

    public void OpenShortActions() => _shortActions?.Popup();
}
#endif
