namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// Who gives way in the Studio window's header, from its start: the app's icon, its name, Back and Forward, the search and
/// the bell. In a narrowing window the search first gets narrower in the middle; then it leaves the middle for the free
/// room beside it; then it narrows to the least that shows its words; then the app's name goes, whole, never cut (the icon
/// stays). The buttons never give way. Nothing lies over anything else at any width (#265: the search covered the name).
/// </summary>
/// <param name="ShowName">Whether the app's name has room.</param>
/// <param name="SearchOffset">From the end of what stands before the search to its start.</param>
/// <param name="SearchWidth">The search's width.</param>
public readonly record struct HeaderFit(bool ShowName, double SearchOffset, double SearchWidth)
{
    /// <summary>The least room on either side of the search.</summary>
    public const double Gap = 12;

    /// <param name="width">The header's width, less its own padding and the caption buttons.</param>
    /// <param name="lead">What stands before the search without the name: the icon, Back and Forward.</param>
    /// <param name="name">The name's whole width with the space beside it.</param>
    /// <param name="bell">The bell's width with its margins, 0 without one.</param>
    /// <param name="wanted">The search's width in a wide window.</param>
    public static HeaderFit For(double width, double lead, double name, double bell, double wanted)
    {
        double Room(double before) => width - before - bell - (2 * Gap);
        var showName = Room(lead + name) >= FawaneesHeader.SearchMinWidth;
        var start = showName ? lead + name : lead;
        var room = Math.Max(0, Room(start));
        var centred = width - (2 * (Math.Max(start, bell) + Gap));
        var search = Math.Min(wanted, Math.Max(centred, Math.Min(FawaneesHeader.SearchCentredMinWidth, room)));
        var left = Math.Max(start + Gap, Math.Min((width - search) / 2, width - bell - Gap - search));
        return new(showName, left - start, search);
    }
}
