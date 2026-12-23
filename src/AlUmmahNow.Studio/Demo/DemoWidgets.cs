#if DEMO_HOOKS
using System.Globalization;
using AlUmmahNow.Studio.Widgets;

namespace AlUmmahNow.Studio.Demo;

/// <summary>The desktop widgets' other states, for review frames (AUN_DEMO_WIDGET_STATE): the demo itself is always signed in and online.</summary>
public static class DemoWidgets
{
    /// <summary>More channels of the first account (AUN_DEMO_WIDGET_CHANNELS=1), each with its own figures and videos: for several widgets side by side.</summary>
    public const string Second = "demo-c4", Third = "demo-c5";

    public static string NameOf(string channel, string language) => (channel, language) switch
    {
        (Second, "ar") => "مجلة الأسرة",
        (Second, _) => "Family Weekly",
        (_, "ar") => "أصوات المجتمع من كل مدينة وقرية",
        _ => "Community Voices from Every Town",
    };

    /// <summary>Its logo, beside the demo's title cards. The second channel has none, and so its initials.</summary>
    public static string? LogoOf(string channel, string? folder) =>
        channel != Second && folder is { Length: > 0 } && Path.GetFullPath(Path.Combine(folder, channel == Third ? "logo-5.png" : "logo-1.png")) is var file && File.Exists(file) ? new Uri(file).AbsoluteUri : null;

    internal static double RateOf(string channel) => channel switch { "demo-c2" => 0.15, Second => 0.37, Third => 2.6, _ => 1 };

    /// <summary>Its busy days are not the first channel's.</summary>
    internal static int TurnOf(string channel) => channel switch { Second => 12, Third => 4, _ => 0 };

    /// <summary>Its videos, by their place in the demo's list; null is all of them. The first is the newest.</summary>
    internal static IReadOnlyList<int>? VideosOf(string channel) => channel switch { Second => [7, 3, 5], Third => [6, 0, 3], _ => null };

    /// <summary>
    /// Other monitors than there are (AUN_DEMO_WIDGET_SCREENS): "two", "three", or a file with a line for each,
    /// <c>id|name|x|y|width|height|scale|main</c>, that may change while the app runs. Empty while the file is being written.
    /// </summary>
    public static IReadOnlyList<ScreenArea>? Screens(string? asked, double textScale = 1)
    {
        if (string.IsNullOrEmpty(asked)) return null;
        ScreenArea main = One("demo-main", "Desk 27", 0, 0, 2560, 1440, 1, main: true), left = One("demo-left", "", -1536, 480, 1536, 960, 1.5) with { BuiltIn = true };
        switch (asked)
        {
            case "two": return [main, left];
            case "three": return [main, left, One("demo-tall", "Tall 24", 2560, -240, 1080, 1920, 1)];
        }

        try
        {
            return File.ReadAllLines(asked).Select(line => line.Split('|')).Where(p => p.Length == 8)
                .Select(p => One(p[0], p[1], Whole(p[2]), Whole(p[3]), Whole(p[4]), Whole(p[5]), double.Parse(p[6], CultureInfo.InvariantCulture), p[7] == "1")).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return [];
        }

        static int Whole(string text) => int.Parse(text, CultureInfo.InvariantCulture);
        ScreenArea One(string id, string name, int x, int y, int width, int height, double scale, bool main = false) =>
            new(id, new PixelBox(x, y, width, height - (int)Math.Round(48 * scale)), scale * textScale, main) { Whole = new PixelBox(x, y, width, height), Name = name };
    }

    public static Func<WidgetSnapshot, WidgetSnapshot>? Of(string? state) => state switch
    {
        "loading" => now => new WidgetSnapshot { Channel = now.Channel, Range = now.Range },
        "signedout" => _ => new WidgetSnapshot { Problem = WidgetProblem.SignedOut },
        "gone" => _ => new WidgetSnapshot { Problem = WidgetProblem.ChannelGone },
        "noaccess" => now => new WidgetSnapshot { Channel = now.Channel is { } c ? c with { SeesAnalytics = false, SeesLive = false } : null, Range = now.Range },
        "offline" => now => With(now with { Period = now.Period with { Value = null, At = null }, Top = now.Top with { Value = null, At = null }, Newest = now.Newest with { Value = null, At = null }, Streams = now.Streams with { Value = null, At = null } }),
        // The last figures, with the time they are from
        "old" => With,
        _ => null,
    };

    private static WidgetSnapshot With(WidgetSnapshot now) => now with
    {
        Period = Old(now.Period),
        Top = Old(now.Top),
        Newest = Old(now.Newest),
        Video = Old(now.Video),
        Streams = Old(now.Streams),
    };

    private static WidgetPiece<T> Old<T>(WidgetPiece<T> piece) where T : class => piece with { Problem = WidgetProblem.Offline, At = piece.At?.AddHours(-3) };
}
#endif
