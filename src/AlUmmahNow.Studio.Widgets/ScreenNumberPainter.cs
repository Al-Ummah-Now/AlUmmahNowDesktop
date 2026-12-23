using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>The large number shown on a monitor for a moment, to see which is which.</summary>
public static class ScreenNumberPainter
{
    private const int Side = 280;

    /// <summary>In the middle of the screen, as large on each whatever its scaling.</summary>
    public static PixelBox Place(ScreenArea screen)
    {
        var side = Math.Min((int)Math.Round(Side * screen.Scale), Math.Min(screen.Whole.Width, screen.Whole.Height));
        return new PixelBox(screen.Whole.X + (screen.Whole.Width - side) / 2, screen.Whole.Y + (screen.Whole.Height - side) / 2, side, side);
    }

    /// <param name="number">In the app's digits</param>
    public static void Paint(SKCanvas canvas, string number, int side)
    {
        var palette = WidgetPalette.Night;
        var inset = side * 0.04f;
        using var panel = new SKRoundRect(SKRect.Create(inset, inset, side - 2 * inset, side - 2 * inset), side * 0.12f);
        using var fill = new SKPaint { Color = palette.Surface, IsAntialias = true };
        using var edge = new SKPaint { Color = palette.Primary, IsAntialias = true, IsStroke = true, StrokeWidth = side * 0.012f };
        canvas.DrawRoundRect(panel, fill);
        canvas.DrawRoundRect(panel, edge);
        var line = WidgetText.Shape(number, side * 0.56f, TextWeight.SemiBold, false);
        using var ink = new SKPaint { Color = palette.Text, IsAntialias = true };
        line.Draw(canvas, (side - line.Width) / 2, side * 0.7f, ink);
    }
}
