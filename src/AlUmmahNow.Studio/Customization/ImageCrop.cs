using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Customization;

/// <summary>A crop frame: its aspect, the saved image size, and whether it shows a round mask (web CROP_SPECS).</summary>
public sealed record CropSpec(double Aspect, int OutputWidth, int OutputHeight, bool Round)
{
    public static readonly CropSpec Avatar = new(1, 800, 800, true);

    /// <summary>Channel covers show full width at about 4:1.</summary>
    public static readonly CropSpec Cover = new(4, 2560, 640, false);

    public static CropSpec For(ChannelImageKind kind) => kind == ChannelImageKind.Avatar ? Avatar : Cover;
}

/// <summary>The part of the source image (its own pixels) that the frame shows.</summary>
public readonly record struct CropRect(double X, double Y, double Width, double Height);

/// <summary>
/// The crop geometry of the web's lib/image-crop.ts: the image is drawn centred in the frame at
/// <c>coverScale × zoom</c> and shifted by an offset in frame pixels; it always covers the whole frame.
/// </summary>
public static class CropGeometry
{
    public const double MinZoom = 1;
    public const double MaxZoom = 4;
    public const double ZoomStep = 0.1;
    public const double KeyStep = 10;
    public const double KeyStepLarge = 50;

    /// <summary>The smallest scale at which the image still covers the frame.</summary>
    public static double CoverScale(double imageW, double imageH, double frameW, double frameH) =>
        imageW <= 0 || imageH <= 0 ? 1 : Math.Max(frameW / imageW, frameH / imageH);

    public static double ClampZoom(double zoom) => Math.Min(MaxZoom, Math.Max(MinZoom, zoom));

    /// <summary>Keeps the scaled image covering the frame.</summary>
    public static (double X, double Y) ClampOffset(double x, double y, double imageW, double imageH, double frameW, double frameH, double scale)
    {
        var maxX = Math.Max(0, ((imageW * scale) - frameW) / 2);
        var maxY = Math.Max(0, ((imageH * scale) - frameH) / 2);
        return (Clean(Math.Min(maxX, Math.Max(-maxX, x))), Clean(Math.Min(maxY, Math.Max(-maxY, y))));
    }

    /// <summary>The region of the source image visible in the frame.</summary>
    public static CropRect SourceRect(double imageW, double imageH, double frameW, double frameH, double scale, double x, double y)
    {
        var left = ((frameW - (imageW * scale)) / 2) + x;
        var top = ((frameH - (imageH * scale)) / 2) + y;
        return new CropRect(Clean(-left / scale), Clean(-top / scale), frameW / scale, frameH / scale);
    }

    /// <summary>Trims a source rect around its centre to the output's aspect, so a frame a pixel off never squeezes the image.</summary>
    public static CropRect FitAspect(CropRect rect, double aspect)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || aspect <= 0) return rect;
        var current = rect.Width / rect.Height;
        if (Math.Abs(current - aspect) < 1e-9) return rect;
        if (current > aspect)
        {
            var w = rect.Height * aspect;
            return rect with { X = Clean(rect.X + ((rect.Width - w) / 2)), Width = w };
        }

        var h = rect.Width / aspect;
        return rect with { Y = Clean(rect.Y + ((rect.Height - h) / 2)), Height = h };
    }

    private static double Clean(double n) => n == 0 ? 0 : n;
}

/// <summary>
/// The crop dialog's state (web ImageCropDialog): drag, wheel, slider and keys move and zoom the image; Apply gives
/// the source rect that the platform draws onto a white <see cref="CropSpec.OutputWidth"/> × height JPEG at quality 90.
/// </summary>
public sealed partial class ImageCropViewModel : ObservableObject
{
    /// <summary>JPEG quality 0.9, as the web's canvas.toBlob.</summary>
    public const double JpegQuality = 0.9;

    /// <summary>The same quality as GdkPixbuf's "quality" option.</summary>
    public const string JpegQualityOption = "90";

    public ImageCropViewModel(ChannelImageKind kind, string fileName, double imageWidth, double imageHeight, double frameWidth, double frameHeight)
    {
        Kind = kind;
        Spec = CropSpec.For(kind);
        FileName = fileName;
        ImageWidth = imageWidth;
        ImageHeight = imageHeight;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
    }

    public ChannelImageKind Kind { get; }
    public CropSpec Spec { get; }
    public string FileName { get; }
    public double ImageWidth { get; }
    public double ImageHeight { get; }
    public double FrameWidth { get; private set; }
    public double FrameHeight { get; private set; }

    [ObservableProperty] private double _zoom = 1;
    [ObservableProperty] private double _offsetX;
    [ObservableProperty] private double _offsetY;

    public string TitleKey => Kind == ChannelImageKind.Avatar ? "studio.crop.avatarTitle" : "studio.crop.coverTitle";

    /// <summary>Image pixels to frame pixels.</summary>
    public double Scale => CropGeometry.CoverScale(ImageWidth, ImageHeight, FrameWidth, FrameHeight) * Zoom;

    /// <summary>Where the image's top-left corner sits in the frame.</summary>
    public double Left => ((FrameWidth - (ImageWidth * Scale)) / 2) + OffsetX;

    public double Top => ((FrameHeight - (ImageHeight * Scale)) / 2) + OffsetY;

    /// <summary>The frame was laid out again at another size: the image is clamped to cover it.</summary>
    public void Resize(double frameWidth, double frameHeight)
    {
        if (frameWidth <= 0 || frameHeight <= 0) return;
        FrameWidth = frameWidth;
        FrameHeight = frameHeight;
        SetOffset(OffsetX, OffsetY);
    }

    /// <summary>Zooms around the frame's centre: the offset scales with the image.</summary>
    public void ZoomTo(double zoom)
    {
        var z = CropGeometry.ClampZoom(zoom);
        var x = OffsetX * z / Zoom;
        var y = OffsetY * z / Zoom;
        Zoom = z;
        SetOffset(x, y);
    }

    public void Move(double dx, double dy) => SetOffset(OffsetX + dx, OffsetY + dy);

    /// <summary>A drag from <paramref name="fromX"/>,<paramref name="fromY"/> (the offset when it started) by the pointer's travel.</summary>
    public void DragTo(double fromX, double fromY, double dx, double dy) => SetOffset(fromX + dx, fromY + dy);

    public void Reset()
    {
        Zoom = 1;
        SetOffset(0, 0);
    }

    /// <summary>The wheel: up zooms in.</summary>
    public void Wheel(double deltaY) => ZoomTo(Zoom + (deltaY < 0 ? CropGeometry.ZoomStep : -CropGeometry.ZoomStep));

    /// <summary>
    /// The keys of the web dialog: arrows move (Shift for larger steps), + and = zoom in, - and _ zoom out, 0 resets.
    /// True when the key was used.
    /// </summary>
    public bool Key(string key, bool shift)
    {
        var step = shift ? CropGeometry.KeyStepLarge : CropGeometry.KeyStep;
        switch (key)
        {
            case "Left": Move(step, 0); return true;
            case "Right": Move(-step, 0); return true;
            case "Up": Move(0, step); return true;
            case "Down": Move(0, -step); return true;
            case "+":
            case "=": ZoomTo(Zoom + CropGeometry.ZoomStep); return true;
            case "-":
            case "_": ZoomTo(Zoom - CropGeometry.ZoomStep); return true;
            case "0": Reset(); return true;
            default: return false;
        }
    }

    /// <summary>The source region to draw onto the output, trimmed to its aspect.</summary>
    public CropRect Source() =>
        CropGeometry.FitAspect(CropGeometry.SourceRect(ImageWidth, ImageHeight, FrameWidth, FrameHeight, Scale, OffsetX, OffsetY), (double)Spec.OutputWidth / Spec.OutputHeight);

    /// <summary>The uploaded file's name: the picked one's, as .jpg.</summary>
    public string OutputName
    {
        get
        {
            var stem = Path.GetFileNameWithoutExtension(FileName);
            return (stem.Length > 0 ? stem : Kind == ChannelImageKind.Avatar ? "avatar" : "cover") + ".jpg";
        }
    }

    private void SetOffset(double x, double y)
    {
        var (cx, cy) = CropGeometry.ClampOffset(x, y, ImageWidth, ImageHeight, FrameWidth, FrameHeight, Scale);
        OffsetX = cx;
        OffsetY = cy;
        OnPropertyChanged(nameof(Scale));
        OnPropertyChanged(nameof(Left));
        OnPropertyChanged(nameof(Top));
    }
}
