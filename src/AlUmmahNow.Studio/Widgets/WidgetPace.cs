namespace AlUmmahNow.Studio.Widgets;

/// <summary>Settings → Update widgets: how often the figures are asked for. One choice for all the widgets, per computer.</summary>
public enum WidgetPace
{
    /// <summary>What changes fast about once a minute; the rest at its own pace.</summary>
    NearRealTime,
    Minutes5,
    Minutes15,
    Minutes30,
    Hour,

    /// <summary>Only when the person asks, and once when there is nothing to show yet.</summary>
    Manual,
}

/// <summary>What one request brings. Each is asked for at its own pace, and only while a widget on the desktop shows it.</summary>
public enum WidgetPart
{
    /// <summary>The channel's analytics for the period: the channel, views, subscribers, watch time and audience widgets share it.</summary>
    Period,

    /// <summary>The same for the period before it, which is over and hardly changes.</summary>
    Before,

    /// <summary>The most watched videos of the period.</summary>
    Top,

    /// <summary>Which video is the newest.</summary>
    Newest,

    /// <summary>The newest video's own figures.</summary>
    Video,

    /// <summary>What is on air, or scheduled.</summary>
    Streams,

    /// <summary>The state of the stream that is on air or about to be: viewers, and whether it started.</summary>
    Air,
}

public static class WidgetPaces
{
    public const WidgetPace Default = WidgetPace.Minutes15;

    /// <summary>In the order Settings and the Widgets page list them.</summary>
    public static readonly IReadOnlyList<WidgetPace> All = Enum.GetValues<WidgetPace>();

    /// <summary>
    /// The server reads every video of a channel to answer <see cref="WidgetPart.Period"/>. For a channel with more than this,
    /// near real time asks for that part every five minutes, as it says of what changes less often.
    /// </summary>
    public const int ManyVideos = 200;

    /// <summary>As saved in the settings. Unknown, or never chosen: the default.</summary>
    public static WidgetPace Parse(string? saved) => Enum.TryParse<WidgetPace>(saved, out var pace) && Enum.IsDefined(pace) ? pace : Default;

    /// <summary>The time between two requests of a part, or null when only the person asks.</summary>
    /// <param name="videos">How many videos the channel has, once known</param>
    public static TimeSpan? Every(WidgetPace pace, WidgetPart part, long videos = 0)
    {
        var chosen = pace switch
        {
            WidgetPace.NearRealTime => TimeSpan.FromMinutes(1),
            WidgetPace.Minutes5 => TimeSpan.FromMinutes(5),
            WidgetPace.Minutes15 => TimeSpan.FromMinutes(15),
            WidgetPace.Minutes30 => TimeSpan.FromMinutes(30),
            WidgetPace.Hour => TimeSpan.FromHours(1),
            _ => (TimeSpan?)null,
        };
        if (chosen is not { } every) return null;
        var least = part switch
        {
            WidgetPart.Before => TimeSpan.FromHours(6),
            WidgetPart.Top => TimeSpan.FromMinutes(15),
            WidgetPart.Newest => TimeSpan.FromMinutes(5),
            WidgetPart.Streams => TimeSpan.FromMinutes(5),
            WidgetPart.Period when videos > ManyVideos => TimeSpan.FromMinutes(5),
            _ => TimeSpan.Zero,
        };
        return every > least ? every : least;
    }

    /// <summary>The parts a widget draws from.</summary>
    public static IReadOnlyList<WidgetPart> PartsOf(WidgetKind kind) => kind switch
    {
        WidgetKind.Channel or WidgetKind.Views or WidgetKind.Subscribers or WidgetKind.WatchTime => [WidgetPart.Period, WidgetPart.Before],
        WidgetKind.Audience => [WidgetPart.Period],
        WidgetKind.Top => [WidgetPart.Top],
        WidgetKind.Latest => [WidgetPart.Newest, WidgetPart.Video],
        _ => [WidgetPart.Streams, WidgetPart.Air],
    };

    /// <summary>The part whose time a widget shows as its own: the one its main figures come from.</summary>
    public static WidgetPart MainPart(WidgetKind kind) => kind switch
    {
        WidgetKind.Top => WidgetPart.Top,
        WidgetKind.Latest => WidgetPart.Video,
        WidgetKind.Live => WidgetPart.Streams,
        _ => WidgetPart.Period,
    };
}
