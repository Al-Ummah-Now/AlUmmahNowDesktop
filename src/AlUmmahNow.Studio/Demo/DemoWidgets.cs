#if DEMO_HOOKS
using AlUmmahNow.Studio.Widgets;

namespace AlUmmahNow.Studio.Demo;

/// <summary>The desktop widgets' other states, for review frames (AUN_DEMO_WIDGET_STATE): the demo itself is always signed in and online.</summary>
public static class DemoWidgets
{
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
