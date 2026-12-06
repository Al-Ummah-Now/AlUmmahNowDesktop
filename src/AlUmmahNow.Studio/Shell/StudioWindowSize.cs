namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// The Studio window's size limits. The Studio is a desktop editor laid out for wide windows (sidebar
/// with the identity menu and the pages; two-column pages), so instead of a phone layout it has a
/// minimum size at which nothing is clipped or truncated. Below <see cref="RailBelow"/> the sidebar
/// shrinks to an icon rail.
/// </summary>
public static class StudioWindowSize
{
    public const int MinWidth = 1024;
    public const int MinHeight = 700;
    public const int DefaultWidth = 1280;
    public const int DefaultHeight = 800;

    /// <summary>Windows narrower than this show the sidebar as an icon rail.</summary>
    public const int RailBelow = 1200;

    public static bool IsRail(double width) => width < RailBelow;

    /// <summary>
    /// The minimum and the first size on a display whose work area is <paramref name="workWidth"/> x <paramref name="workHeight"/>
    /// effective pixels: never larger than it. (At 150% a 1920x1080 laptop has 1280x672: the full minimum would not fit.)
    /// </summary>
    public static (int MinWidth, int MinHeight, int Width, int Height) Fit(int width, int height, double workWidth, double workHeight)
    {
        int Cap(int value, double work) => work >= 1 ? Math.Min(value, (int)Math.Floor(work)) : value;
        return (Cap(MinWidth, workWidth), Cap(MinHeight, workHeight), Cap(width, workWidth), Cap(height, workHeight));
    }

    /// <summary>CI screenshots: "WIDTHxHEIGHT" (AUN_WINDOW_SIZE), clamped to the minimum; else the default.</summary>
    public static (int Width, int Height) Initial(string? value) =>
        Parse(value) is { } size ? (Math.Max(size.Width, MinWidth), Math.Max(size.Height, MinHeight)) : (DefaultWidth, DefaultHeight);

    /// <summary>"WIDTHxHEIGHT" as two positive numbers, or null.</summary>
    public static (int Width, int Height)? Parse(string? value) =>
        value != null && value.Split('x') is { Length: 2 } wh && int.TryParse(wh[0], out var w) && int.TryParse(wh[1], out var h) && w > 0 && h > 0
            ? (w, h)
            : null;
}
