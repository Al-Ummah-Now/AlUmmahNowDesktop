using AlUmmahNow.App.I18n;

namespace AlUmmahNow.Studio.Widgets;

/// <summary>What the monitors are called on the page, in the menus and by a screen reader.</summary>
public static class WidgetScreenWords
{
    /// <summary>"Screen 2, DELL U2720Q, Main"</summary>
    public static string Named(ScreenArea screen, Localizer l) => List(l, Numbered(screen, l), NameOf(screen, l), IsMain(screen, l));

    /// <summary>"Screen 2"</summary>
    public static string Numbered(ScreenArea screen, Localizer l) => l.Format("studio.widgets.screen.number", l.Plain(screen.Number));

    /// <summary>"DELL U2720Q, 2560 × 1440, Main"</summary>
    public static string About(ScreenArea screen, Localizer l) =>
        List(l, NameOf(screen, l), l.Format("studio.widgets.screen.pixels", l.Plain(screen.Whole.Width), l.Plain(screen.Whole.Height)), IsMain(screen, l));

    public static string NameOf(ScreenArea screen, Localizer l) => screen.BuiltIn ? l["studio.widgets.screen.builtIn"] : screen.Name;

    /// <summary>Not all are on the chosen screen: what a person should know about it. Null when there is nothing to say.</summary>
    public static string? Note(WidgetScene scene, Localizer l)
    {
        if (scene.Screens.Count < 2) return null;
        if (scene.ScreenAway) return scene.ScreenName is { Length: > 0 } name ? l.Format("studio.widgets.screen.awayNamed", name) : l["studio.widgets.screen.away"];
        if (scene.NoRoom > 0) return l.Format("studio.widgets.screen.waiting", l.Number(scene.NoRoom));
        return scene.Elsewhere > 0 ? l.Format("studio.widgets.screen.elsewhere", l.Number(scene.Elsewhere)) : null;
    }

    /// <summary>The screen had no room for these, so they were not moved to it.</summary>
    public static string Full(ScreenArea screen, IReadOnlyList<WidgetKind> stayed, Localizer l) => stayed.Count == 1
        ? l.Format("studio.widgets.screen.fullOne", Numbered(screen, l), WidgetFaces.NameOf(stayed[0], l))
        : l.Format("studio.widgets.screen.fullSome", Numbered(screen, l), List(l, stayed.Select(k => WidgetFaces.NameOf(k, l)).ToArray()));

    private static string IsMain(ScreenArea screen, Localizer l) => screen.Primary ? l["studio.widgets.screen.isMain"] : "";

    private static string List(Localizer l, params string[] parts) => string.Join(l.IsRtl ? "، " : ", ", parts.Where(p => p.Length > 0));
}
