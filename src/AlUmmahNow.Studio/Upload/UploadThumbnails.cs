namespace AlUmmahNow.Studio.Upload;

/// <summary>A frame of the video, or an image the uploader chose (web ThumbnailUploadSection).</summary>
public enum ThumbnailKind { Frame, Custom }

/// <summary>The thumbnail one staged file is uploaded with: sent to the video's thumbnail once the server has the video.</summary>
public sealed class UploadThumbnail
{
    public ThumbnailKind Kind { get; init; }

    /// <summary>Where in the video the frame is, in percent (Frame only).</summary>
    public int Position { get; init; }

    /// <summary>The image's own name (Custom), or <c>frame-25.jpg</c>.</summary>
    public string FileName { get; init; } = "";

    /// <summary><c>image/jpeg</c>, <c>image/png</c> or <c>image/webp</c>.</summary>
    public string ContentType { get; init; } = "image/jpeg";

    public byte[] Bytes { get; init; } = Array.Empty<byte>();
}

/// <summary>A picture of a local video at a point of its length; null when it can't be decoded.</summary>
public interface IFrameGrabber
{
    /// <param name="fraction">0 to 1 of the video's length.</param>
    /// <param name="width">The picture's width; the height keeps the video's shape.</param>
    Task<byte[]?> FrameAsync(string path, double fraction, int width, CancellationToken cancellationToken = default);
}

/// <summary>The web form's thumbnail rules (thumbnailValidator.ts, ThumbnailUploadSection.tsx).</summary>
public static class ThumbnailRules
{
    /// <summary>The frames offered, in percent of the video's length (web extractVideoFrames).</summary>
    public static readonly IReadOnlyList<int> FramePositions = new[] { 10, 25, 50, 75, 90 };

    /// <summary>The frame sent as the thumbnail; the offered tiles are drawn from it.</summary>
    public const int FrameWidth = 1280;

    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MinLong = 320;
    public const int MinShort = 180;

    /// <summary>Within this the image and the video have one shape (the server crops nothing: it refuses another shape).</summary>
    public const double ShapeTolerance = 0.02;

    /// <summary>
    /// Why an image can't be the thumbnail (a <c>studio.upload.thumbnail.*</c> key), or null. JPEG, PNG or WebP by its first
    /// bytes (never the name), at most 2 MB, at least 320×180 either way, and the video's shape when it is known.
    /// </summary>
    public static string? Problem(byte[] bytes, (int Width, int Height)? video, out string contentType)
    {
        contentType = ImageType(bytes) ?? "";
        if (contentType.Length == 0) return "studio.upload.thumbnail.invalidType";
        if (bytes.Length > MaxBytes) return "studio.upload.thumbnail.tooLarge";
        if (ImageSize(bytes) is not { } size) return "studio.upload.thumbnail.invalidType";
        if (Math.Max(size.Width, size.Height) < MinLong || Math.Min(size.Width, size.Height) < MinShort) return "studio.upload.thumbnail.tooSmall";
        if (video is { Width: > 0, Height: > 0 } v && !SameShape(size, v)) return "studio.upload.thumbnail.wrongShape";
        return null;
    }

    public static bool SameShape((int Width, int Height) a, (int Width, int Height) b) =>
        Math.Abs((double)a.Width / a.Height - (double)b.Width / b.Height) <= ShapeTolerance * ((double)b.Width / b.Height);

    /// <summary>JPEG, PNG or WebP by its first bytes.</summary>
    public static string? ImageType(byte[] b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "image/png";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        return null;
    }

    /// <summary>The picture's size from its header (PNG IHDR, a JPEG SOF marker, WebP VP8/VP8L/VP8X); null when unreadable.</summary>
    public static (int Width, int Height)? ImageSize(byte[] b)
    {
        switch (ImageType(b))
        {
            case "image/png":
                return b.Length >= 24 ? Positive(Be32(b, 16), Be32(b, 20)) : null;
            case "image/jpeg":
                for (var i = 2; i + 9 < b.Length;)
                {
                    if (b[i] != 0xFF)
                    {
                        i++;
                        continue;
                    }

                    var marker = b[i + 1];
                    if (marker == 0xFF)
                    {
                        i++;
                        continue;
                    }

                    if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
                    {
                        i += 2;
                        continue;
                    }

                    var length = (b[i + 2] << 8) | b[i + 3];
                    // SOF0–SOF15, not DHT (C4), JPG (C8) or DAC (CC)
                    if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    {
                        return Positive((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                    }

                    if (length < 2) return null;
                    i += 2 + length;
                }

                return null;
            case "image/webp":
                if (b.Length < 30) return null;
                var chunk = System.Text.Encoding.ASCII.GetString(b, 12, 4);
                return chunk switch
                {
                    "VP8 " => Positive(Le16(b, 26) & 0x3FFF, Le16(b, 28) & 0x3FFF),
                    "VP8L" => Positive(1 + (((b[22] & 0x3F) << 8) | b[21]), 1 + ((b[24] & 0x0F) << 10 | b[23] << 2 | (b[22] & 0xC0) >> 6)),
                    "VP8X" => Positive(1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16)),
                    _ => null,
                };
            default:
                return null;
        }
    }

    private static (int, int)? Positive(int width, int height) => width > 0 && height > 0 ? (width, height) : null;

    private static int Be32(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];

    private static int Le16(byte[] b, int i) => b[i] | (b[i + 1] << 8);
}
