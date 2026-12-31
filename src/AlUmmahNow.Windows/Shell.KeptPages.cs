using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Windows;

/// <summary>Back from the player shows the page as it was left, at the same place.</summary>
public sealed partial class Shell
{
    private sealed record KeptPage(FrameworkElement Content, Action? Unbind, CancellationTokenSource? Search, ViewerBrowsePageViewModel? Browse, Action? ShowLive, double Offset, Control? Focus);

    private readonly KeptPages<KeptPage> _kept;

    /// <summary>The page in the window, what it was drawn with, and whether it is one that was come back to.</summary>
    private (Route Route, string Look, FrameworkElement Content, bool IsKept)? _shown;

    private string Look() => string.Join("|", _localizer.Language, _settings.Theme, _auth.Subject, _identity?.ChannelId, Home.State, Home.Rails.Count);

    private static bool IsInside(DependencyObject? element, DependencyObject page)
    {
        for (; element != null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, page)) return true;
        return false;
    }

    /// <summary>Takes the page out of the window, bound as it is, when the player opens over it.</summary>
    private void KeepShownPage()
    {
        var focus = _root.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) as Control : null;
        _shortFocus = focus?.Name is PreviousShort or PlayShort or NextShort ? focus.Name : null;
        if (_shown is not { } shown || Updates?.IsForced == true || !_kept.Keeps(shown.Route) || shown.Content.Parent is not Panel parent) return;
        _shown = null;
        var kept = new KeptPage(shown.Content, _unbind, _searchView, _browsePage, _showLive, (shown.Content as ScrollViewer)?.VerticalOffset ?? 0,
            IsInside(focus, shown.Content) ? focus : null);
        (_unbind, _searchView, _browsePage, _showLive) = (null, null, null, null);
        parent.Children.Remove(shown.Content);
        _kept.Keep(shown.Route, shown.Look, kept);
    }

    private FrameworkElement ShowKeptPage(KeptPage kept)
    {
        (_unbind, _searchView, _browsePage, _showLive) = (kept.Unbind, kept.Search, kept.Browse, kept.ShowLive);
        void Return(object sender, RoutedEventArgs e)
        {
            kept.Content.Loaded -= Return;
            kept.Focus?.Focus(FocusState.Programmatic);
            if (kept.Content is not ScrollViewer scroll) return;
            // As high as it was, before it can go so far down
            scroll.UpdateLayout();
            scroll.ChangeView(null, kept.Offset, null, disableAnimation: true);
        }

        kept.Content.Loaded += Return;
        return kept.Content;
    }

    private static void DropKeptPage(KeptPage kept)
    {
        kept.Unbind?.Invoke();
        kept.Search?.Cancel();
        kept.Search?.Dispose();
    }
}
