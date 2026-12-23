using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>A desktop picture drawn here, so it is ours to publish: behind the previews on the Widgets page and in review frames.</summary>
public static class WidgetWallpaper
{
    /// <summary>Dunes under a night sky, or in the morning.</summary>
    public static SKImage Draw(int width, int height, bool dark)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        SKColor[] sky = dark ? [new(0x07, 0x0C, 0x1C), new(0x14, 0x20, 0x3E), new(0x3A, 0x35, 0x55), new(0x8A, 0x5A, 0x55)] : [new(0x8F, 0xB9, 0xD6), new(0xC3, 0xDA, 0xE4), new(0xF3, 0xE4, 0xCF), new(0xFA, 0xD9, 0xAE)];
        using (var paint = new SKPaint { Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height * 0.72f), sky, [0, 0.4f, 0.78f, 1], SKShaderTileMode.Clamp), IsDither = true }) canvas.DrawRect(0, 0, width, height, paint);
        var random = new Random(19);
        if (dark)
            for (var i = 0; i < 420; i++)
            {
                using var star = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha((byte)random.Next(40, 210)) };
                var y = (float)(Math.Pow(random.NextDouble(), 1.6) * height * 0.55);
                canvas.DrawCircle((float)random.NextDouble() * width, y, 0.5f + (float)random.NextDouble() * 1.1f, star);
            }
        var sun = new SKPoint(width * 0.36f, height * (dark ? 0.24f : 0.44f));
        using (var glow = new SKPaint { IsAntialias = true, Shader = SKShader.CreateRadialGradient(sun, height * 0.42f, [new SKColor(0xFF, 0xF1, 0xD0, dark ? (byte)70 : (byte)200), new SKColor(0xFF, 0xF1, 0xD0, 0)], SKShaderTileMode.Clamp), IsDither = true }) canvas.DrawCircle(sun, height * 0.42f, glow);
        using (var disc = new SKPaint { IsAntialias = true, Color = dark ? new SKColor(0xF4, 0xEC, 0xD8) : new SKColor(0xFF, 0xF8, 0xE6) })
        {
            using var moon = new SKPath();
            moon.AddCircle(sun.X, sun.Y, height * 0.036f);
            if (dark)
            {
                using var bite = new SKPath();
                bite.AddCircle(sun.X + height * 0.02f, sun.Y - height * 0.008f, height * 0.032f);
                using var crescent = moon.Op(bite, SKPathOp.Difference);
                canvas.DrawPath(crescent, disc);
            }
            else canvas.DrawPath(moon, disc);
        }
        (SKColor Lit, SKColor Shade)[] dunes = dark
            ? [(new(0x4A, 0x3A, 0x52), new(0x2B, 0x26, 0x40)), (new(0x3B, 0x2F, 0x45), new(0x1C, 0x1B, 0x30)), (new(0x2A, 0x24, 0x38), new(0x10, 0x13, 0x22)), (new(0x18, 0x19, 0x2A), new(0x07, 0x0A, 0x14))]
            : [(new(0xEB, 0xC7, 0x98), new(0xD9, 0xAC, 0x7C)), (new(0xE6, 0xB5, 0x7E), new(0xC9, 0x91, 0x5E)), (new(0xDC, 0xA2, 0x68), new(0xB5, 0x79, 0x48)), (new(0xC8, 0x89, 0x52), new(0x96, 0x5E, 0x36))];
        for (var layer = 0; layer < dunes.Length; layer++)
        {
            var top = height * (0.6f + layer * 0.1f);
            using var dune = new SKPath();
            dune.MoveTo(0, height);
            for (var x = 0; x <= width; x += 8)
            {
                var t = x / (double)width * Math.PI * 2;
                dune.LineTo(x, top - (float)(Math.Sin(t * (0.8 + layer * 0.35) + layer * 1.9) * height * 0.055 + Math.Sin(t * (1.9 + layer * 0.3) + layer * 2.7) * height * 0.018));
            }
            dune.LineTo(width, height);
            dune.Close();
            using var sand = new SKPaint { IsAntialias = true, IsDither = true, Shader = SKShader.CreateLinearGradient(new SKPoint(width * 0.35f, top - height * 0.07f), new SKPoint(width * 0.6f, top + height * 0.3f), [dunes[layer].Lit, dunes[layer].Shade], SKShaderTileMode.Clamp) };
            canvas.DrawPath(dune, sand);
        }
        return surface.Snapshot();
    }
}
