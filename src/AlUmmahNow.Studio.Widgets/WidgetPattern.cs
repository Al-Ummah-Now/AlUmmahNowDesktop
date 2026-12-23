using System.Collections.Concurrent;
using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>
/// The ornament in a widget's far top corner: eight-pointed stars joined by interlaced bands, as on carved screens and lantern
/// glass. It is drawn from polygons in contact: from the middle of every edge of a tiling of octagons and squares two lines
/// leave at 67.5 degrees. A band is two fine lines, and where bands meet they open into each other.
/// The shapes are made once per size and side; Al Ummah Now Tools and Studio have the same.
/// </summary>
public static class WidgetPattern
{
    /// <summary>From star to star</summary>
    private const float Period = 104;

    /// <summary>The middle of the first star, from the far top corner</summary>
    private const float FromEnd = 44, FromTop = 40;

    /// <summary>A band's width, and that of the gap between its two lines</summary>
    private const float Band = 4.6f, Gap = 2.8f;

    private const float BandInk = 0.6f, StarInk = 0.1f;

    /// <summary>How much of the pattern stays behind words</summary>
    private const float BehindWords = 0.2f;

    /// <summary>The most a line covers there</summary>
    internal const float InkBehindWords = BandInk * BehindWords;

    /// <summary>One period of the lines, from x, y to x, y; the star's middle is 0, 0.</summary>
    private static readonly float[] Lines =
    [
        0.5f, 0, 0.07322f, 0.17678f, 0.5f, 0, 0.07322f, -0.17678f, 0.35355f, 0.35355f, -0.07322f, 0.17678f, 0.35355f, 0.35355f, 0.17678f, -0.07322f,
        0, 0.5f, -0.17678f, 0.07322f, 0, 0.5f, 0.17678f, 0.07322f, -0.35355f, 0.35355f, -0.17678f, -0.07322f, -0.35355f, 0.35355f, 0.07322f, 0.17678f,
        -0.5f, 0, -0.07322f, -0.17678f, -0.5f, 0, -0.07322f, 0.17678f, -0.35355f, -0.35355f, 0.07322f, -0.17678f, -0.35355f, -0.35355f, -0.17678f, 0.07322f,
        0, -0.5f, 0.17678f, -0.07322f, 0, -0.5f, -0.17678f, -0.07322f, 0.35355f, -0.35355f, 0.17678f, 0.07322f, 0.35355f, -0.35355f, -0.07322f, -0.17678f,
        0.64645f, 0.64645f, 0.5f, 0.58579f, 0.64645f, 0.64645f, 0.58579f, 0.5f, 0.35355f, 0.64645f, 0.41421f, 0.5f, 0.35355f, 0.64645f, 0.5f, 0.58579f,
        0.35355f, 0.35355f, 0.5f, 0.41421f, 0.35355f, 0.35355f, 0.41421f, 0.5f, 0.64645f, 0.35355f, 0.58579f, 0.5f, 0.64645f, 0.35355f, 0.5f, 0.41421f,
    ];

    private static readonly float[] Star =
    [
        0.5f, 0, 0.25f, 0.10355f, 0.35355f, 0.35355f, 0.10355f, 0.25f, 0, 0.5f, -0.10355f, 0.25f, -0.35355f, 0.35355f, -0.25f, 0.10355f,
        -0.5f, 0, -0.25f, -0.10355f, -0.35355f, -0.35355f, -0.10355f, -0.25f, 0, -0.5f, 0.10355f, -0.25f, 0.35355f, -0.35355f, 0.25f, -0.10355f,
    ];

    /// <param name="Bands">Every band at its full width, as one shape</param>
    /// <param name="Gaps">What is taken out of their middle, as one shape: that opens the crossings</param>
    internal sealed record Shapes(SKPath Bands, SKPath Gaps, SKPath Stars);

    private static readonly ConcurrentDictionary<(float Width, float Height, bool Mirrored), Lazy<Shapes>> Made = new();

    internal static Shapes Of(float width, float height, bool mirrored) =>
        Made.GetOrAdd((width, height, mirrored), key => new Lazy<Shapes>(() => Make(key.Width, key.Height, key.Mirrored))).Value;

    /// <summary>How far from the corner the last of it is seen</summary>
    internal static float ReachOf(float width, float height) => width <= height ? width * (width < 300 ? 0.92f : 0.84f) : width * 0.67f;

    /// <param name="mirrored">For a language read from the right: the far corner is the left one</param>
    /// <param name="words">Where something is written: the pattern is quieter there</param>
    public static void Paint(SKCanvas canvas, float width, float height, bool mirrored, SKColor colour, IReadOnlyList<SKRect> words)
    {
        var shapes = Of(width, height, mirrored);
        var all = new SKRect(0, 0, width, height);
        canvas.SaveLayer(all, null);
        using (var ink = new SKPaint { IsAntialias = true, Color = colour.WithAlpha(Alpha(BandInk)) })
        {
            canvas.DrawPath(shapes.Bands, ink);
            ink.BlendMode = SKBlendMode.DstOut;
            ink.Color = SKColors.Black;
            canvas.DrawPath(shapes.Gaps, ink);
            ink.BlendMode = SKBlendMode.DstOver;
            ink.Color = colour.WithAlpha(Alpha(StarInk));
            canvas.DrawPath(shapes.Stars, ink);
        }

        using (var fade = new SKPaint
        {
            BlendMode = SKBlendMode.DstIn,
            Shader = SKShader.CreateRadialGradient(new SKPoint(mirrored ? 0 : width, 0), ReachOf(width, height), [SKColors.White, SKColors.White.WithAlpha(Alpha(0.7f)), SKColors.White.WithAlpha(0)], [0, 0.45f, 1], SKShaderTileMode.Clamp),
        }) canvas.DrawRect(all, fade);

        if (words.Count > 0)
        {
            // One shape for all of them, so two that touch are not quiet twice
            using var quiet = new SKPath();
            foreach (var word in words) quiet.AddRoundRect(SKRect.Inflate(word, 5, 3), 6, 6);
            using var hush = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.DstOut, Color = SKColors.Black.WithAlpha(Alpha(1 - BehindWords)), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3) };
            canvas.DrawPath(quiet, hush);
        }

        canvas.Restore();
    }

    private static byte Alpha(float part) => (byte)Math.Round(255 * part);

    private static Shapes Make(float width, float height, bool mirrored)
    {
        using var lines = new SKPath();
        foreach (var (from, to) in LinesOf(width, height, mirrored))
        {
            lines.MoveTo(from);
            lines.LineTo(to);
        }

        var stars = new SKPath();
        foreach (var middle in Middles(width, height, mirrored)) stars.AddPoly([.. Enumerable.Range(0, Star.Length / 2).Select(i => At(middle, Star, 2 * i))]);
        var shapes = new Shapes(Outline(lines, Band), Outline(lines, Gap), stars);
        // They are drawn from two threads: what a path works out on first use is worked out here
        foreach (var path in new[] { shapes.Bands, shapes.Gaps, shapes.Stars }) _ = (path.Bounds, path.IsConvex);
        return shapes;
    }

    internal static IEnumerable<(SKPoint From, SKPoint To)> LinesOf(float width, float height, bool mirrored) =>
        from middle in Middles(width, height, mirrored)
        from i in Enumerable.Range(0, Lines.Length / 4)
        select (At(middle, Lines, 4 * i), At(middle, Lines, 4 * i + 2));

    private static SKPoint At(SKPoint middle, float[] points, int i) => new(middle.X + points[i] * Period, middle.Y + points[i + 1] * Period);

    /// <summary>The middles of the stars that are seen, whole or in part.</summary>
    private static IEnumerable<SKPoint> Middles(float width, float height, bool mirrored)
    {
        var corner = new SKPoint(mirrored ? 0 : width, 0);
        // A tile's own lines go a little more than half a period around its middle
        for (var y = FromTop - Period; y - Period < height; y += Period)
            for (var fromEnd = FromEnd - Period; fromEnd - Period < width; fromEnd += Period)
            {
                var middle = new SKPoint(mirrored ? fromEnd : width - fromEnd, y);
                if (SKPoint.Distance(middle, corner) <= ReachOf(width, height) + Period) yield return middle;
            }
    }

    /// <summary>All lines at this width as one shape: every piece is wound the same way, so where they overlap they are filled once.</summary>
    private static SKPath Outline(SKPath lines, float width)
    {
        using var pen = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        return pen.GetFillPath(lines);
    }
}
