using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;

namespace AlUmmahNow.Linux;

/// <summary>Back from the player shows the page as it was left, at the same place.</summary>
public sealed partial class MainWindow
{
    private sealed record KeptPage(Gtk.Widget Content, Action? Unbind, CancellationTokenSource? Search, ViewerBrowsePageViewModel? Browse, Action? ShowLive, double Offset, Gtk.Widget? Focus);

    private KeptPages<KeptPage> _kept = null!;

    /// <summary>The page in the window, what it was drawn with, and whether it is one that was come back to.</summary>
    private (Route Route, string Look, Gtk.Widget Content, bool IsKept)? _shown;

    private string Look() => string.Join("|", _localizer.Language, _settings.Theme, _auth.Subject, _identity?.ChannelId, _home.State, _home.Rails.Count);

    private static Gtk.Adjustment? OffsetOf(Gtk.Widget content) => (content as Gtk.ScrolledWindow)?.GetVadjustment();

    /// <summary>Takes the page out of the window, bound as it is, when the player opens over it.</summary>
    private void KeepShownPage()
    {
        var focus = _window.GetFocus();
        _shortFocus = focus?.GetName() is PreviousShort or PlayShort or NextShort ? focus.GetName() : null;
        if (_shown is not { } shown || Updates?.IsForced == true || !_kept.Keeps(shown.Route) || shown.Content.GetParent() is not Gtk.Box parent) return;
        _shown = null;
        var kept = new KeptPage(shown.Content, _unbindWatch, _searchView, _browsePage, _showLive, OffsetOf(shown.Content)?.GetValue() ?? 0,
            focus?.IsAncestor(shown.Content) == true ? focus : null);
        (_unbindWatch, _searchView, _browsePage, _showLive) = (null, null, null, null);
        parent.Remove(shown.Content);
        _kept.Keep(shown.Route, shown.Look, kept);
    }

    private Gtk.Widget ShowKeptPage(KeptPage kept)
    {
        (_unbindWatch, _searchView, _browsePage, _showLive) = (kept.Unbind, kept.Search, kept.Browse, kept.ShowLive);
        _page.After(() =>
        {
            FocusQuietly(kept.Focus);
            Return();
            // Once more when it is laid out, in a window that may be another size
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_LOW, () =>
            {
                Return();
                return false;
            });
        });
        return kept.Content;

        void Return()
        {
            if (kept.Content.GetParent() != null) OffsetOf(kept.Content)?.SetValue(kept.Offset);
        }
    }

    private static void DropKeptPage(KeptPage kept)
    {
        kept.Unbind?.Invoke();
        kept.Search?.Cancel();
        kept.Search?.Dispose();
    }
}
