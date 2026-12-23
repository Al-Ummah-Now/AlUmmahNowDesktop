using System.Runtime.InteropServices;
using AlUmmahNow.Studio.Widgets;
using SkiaSharp;
using static AlUmmahNow.Studio.WindowsApp.Widgets.Win32;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>A drawing as all there is of a layered window, each pixel with its own transparency.</summary>
internal static class LayeredPicture
{
    /// <returns>Whether Windows took it; the reason is the last Windows error</returns>
    public static bool Put(nint window, PixelBox box, Action<SKCanvas> paint)
    {
        var info = new BitmapInfo { Size = Marshal.SizeOf<BitmapInfo>(), Width = box.Width, Height = -box.Height, Planes = 1, Bits = 32 };
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
        if (bitmap == 0)
        {
            DeleteDC(memory);
            ReleaseDC(0, screen);
            return false;
        }
        var before = SelectObject(memory, bitmap);
        try
        {
            using (var surface = SKSurface.Create(new SKImageInfo(box.Width, box.Height, SKColorType.Bgra8888, SKAlphaType.Premul), bits, box.Width * 4))
            {
                surface.Canvas.Clear(SKColors.Transparent);
                paint(surface.Canvas);
                surface.Canvas.Flush();
            }
            var to = new Point { X = box.X, Y = box.Y };
            var size = new Win32.Size { Width = box.Width, Height = box.Height };
            var from = new Point();
            var blend = new Blend { Alpha = 255, Format = 1 };
            const uint byAlpha = 2;
            return UpdateLayeredWindow(window, screen, ref to, ref size, memory, ref from, 0, ref blend, byAlpha);
        }
        finally
        {
            SelectObject(memory, before);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }
}
