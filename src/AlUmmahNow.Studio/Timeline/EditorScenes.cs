namespace AlUmmahNow.Studio.Timeline;

/// <summary>
/// The editor's CI scene (both platforms): after the cut, a bilingual lower third with the demo channel's name and a
/// centred title naming the second clip. The checks sample the export at <see cref="PreviewMs"/>.
/// </summary>
public static class EditorScenes
{
    public const long PreviewMs = 1500;

    /// <summary>Before the lower third comes in (600 ms): the export has no box there.</summary>
    public const long BeforeTitlesMs = 300;

    public static IReadOnlyList<(long StartMs, TitleKind Kind, string Arabic, string English)> Titles { get; } = new[]
    {
        (600L, TitleKind.LowerThird, "قناة النور", "Noor Channel"),
        (5200L, TitleKind.Title, "حديث الأسبوع: الرفق", "Hadith of the week: kindness"),
    };
}

/// <summary>One of the <see cref="ExportCheck"/> checks of an exported picture, read through <paramref name="pixel"/>.</summary>
public delegate bool ExportFrameCheck(EditorViewModel vm, Func<int, int, (byte R, byte G, byte B)> pixel, out string detail);

/// <summary>CI: is the lower third in the exported picture? Its box's bottom padding is plain background colour.</summary>
public static class ExportCheck
{
    /// <summary>The box is at its place in the picture at <see cref="EditorScenes.PreviewMs"/>.</summary>
    public static bool TitleDrawn(EditorViewModel vm, Func<int, int, (byte R, byte G, byte B)> pixel, out string detail) =>
        Check(vm, pixel, drawn: true, out detail);

    /// <summary>
    /// The same place in the picture at <see cref="EditorScenes.BeforeTitlesMs"/> shows the video, not the box: the
    /// check tells a picture with the title from one without it.
    /// </summary>
    public static bool TitleAbsent(EditorViewModel vm, Func<int, int, (byte R, byte G, byte B)> pixel, out string detail) =>
        Check(vm, pixel, drawn: false, out detail);

    /// <summary>The frame checked is the one asked for (within a frame at 30 fps), not one left from before a seek.</summary>
    public static bool FrameIsAt(long askedMs, long frameMs) => frameMs >= 0 && Math.Abs(frameMs - askedMs) <= 40;

    private static bool Check(EditorViewModel vm, Func<int, int, (byte R, byte G, byte B)> pixel, bool drawn, out string detail)
    {
        var s = vm.Settings;
        var title = TitleLayout.At(vm.Titles, EditorScenes.PreviewMs).FirstOrDefault(t => t.Style.Position == CoreBridge.Studio.TitlePosition.LowerThird);
        if (title?.Style.Background is not { } background)
        {
            detail = "no boxed lower third at the checked time";
            return false;
        }

        // The box's bottom edge and padding don't depend on the text, so a rough measure places the sample.
        var placement = TitleLayout.Place(title, vm.Decor, s.Width, s.Height, (_, _, px, _, max) => (Math.Min(max, s.Width * 0.2), px * 1.3), 1);
        var box = placement.Background!.Value;
        var pad = TitleLayout.FontPx(title.Style.SizePt, s.Height) * 0.45;
        var inside = ((int)(box.X + (box.Width / 2)), (int)(box.Bottom - (pad * 0.35)));
        var outside = (s.Width / 2, (int)(s.Height * 0.3));
        var want = TitleTemplates.Rgb(background, background);
        var got = pixel(inside.Item1, inside.Item2);
        var away = pixel(outside.Item1, outside.Item2);
        bool Near((byte R, byte G, byte B) p, int within) =>
            Math.Abs(p.R - (want.R * 255)) <= within && Math.Abs(p.G - (want.G * 255)) <= within && Math.Abs(p.B - (want.B * 255)) <= within;
        var video = !Near(away, 48) && away.R + away.G + away.B > 60;
        // A drawn box reads within a few levels of its colour; the video under it (the bars' near-black strip) is
        // about 50 levels off in blue, so "no box" allows half the drawn check's margin.
        var ok = video && (drawn ? Near(got, 48) : !Near(got, 24));
        detail = $"{(drawn ? "want" : "no")} {background} at {inside} got {got}; video at {outside} {away}; {(ok ? "ok" : drawn ? "MISSING" : "PRESENT")}";
        return ok;
    }
}
