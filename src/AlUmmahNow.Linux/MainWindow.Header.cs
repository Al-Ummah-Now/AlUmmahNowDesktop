using AlUmmahNow.App.Navigation;

namespace AlUmmahNow.Linux;

/// <summary>
/// The header in a narrow window (<see cref="ViewerHeaderFit"/>). GTK keeps the window as wide as its buttons need, but
/// the search field shrank to a few pixels first: it takes a row of its own, and the window can get narrower.
/// </summary>
public sealed partial class MainWindow
{
    private Gtk.Box? _searchBox;
    private Gtk.Box _searchRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);

    private void KeepHeaderFitted()
    {
        if (_header is not { } header || _searchBox is not { } search) return;
        var width = _window.GetWidth();
        if (width <= 0) _window.GetDefaultSize(out width, out int _);
        // Before the first frame: a header in one row would keep the window from opening as narrow as it was asked to
        FitHeader(header, search, width);
        header.AddTickCallback((widget, _) =>
        {
            if (widget.GetWidth() is > 0 and var now) FitHeader(header, search, now);
            return true;
        });
    }

    private void FitHeader(Adw.HeaderBar header, Gtk.Box search, int width)
    {
        var below = _searchRow.GetVisible();
        header.Measure(Gtk.Orientation.Horizontal, -1, out var buttons, out _, out _, out _);
        search.Measure(Gtk.Orientation.Horizontal, -1, out var least, out var whole, out _, out _);
        if (!below) buttons -= least;
        // No name here, and the theme button is an icon already
        var wanted = ViewerHeaderFit.For(width, buttons, 0, 0, 0, whole).SearchBelow;
        if (wanted == below) return;
        if (wanted)
        {
            // A title of its own, or the bar shows the window's
            header.SetTitleWidget(Gtk.Box.New(Gtk.Orientation.Horizontal, 0));
            _searchRow.Append(search);
        }
        else
        {
            _searchRow.Remove(search);
            header.SetTitleWidget(search);
        }

        search.SetHexpand(wanted);
        search.GetFirstChild()?.SetHexpand(wanted);
        _searchRow.SetVisible(wanted);
    }
}
