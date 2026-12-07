using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Upload;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// A frame of a local video as a JPEG (the upload form's thumbnail frames), read with Media Foundation through a one-clip
/// MediaComposition, the way the editor's preview reads its frames.
/// </summary>
internal sealed class MediaFrameGrabber : IFrameGrabber
{
    private static readonly Logger Logger = Log.For("ui");

    public async Task<byte[]?> FrameAsync(string path, double fraction, int width, CancellationToken cancellationToken = default)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(cancellationToken);
            var clip = await MediaClip.CreateFromFileAsync(file).AsTask(cancellationToken);
            var composition = new MediaComposition();
            composition.Clips.Add(clip);
            var video = clip.GetVideoEncodingProperties();
            var shape = video is { Width: > 0, Height: > 0 } ? (double)video.Height / video.Width : 9.0 / 16;
            // Even sides: some decoders refuse odd ones
            var height = Math.Max(2, (int)Math.Round(width * shape / 2) * 2);
            // Short of the very end, where there may be no frame left to show
            var at = TimeSpan.FromTicks((long)(clip.OriginalDuration.Ticks * Math.Clamp(fraction, 0, 0.98)));
            using var frame = await composition.GetThumbnailAsync(at, width, height, VideoFramePrecision.NearestFrame).AsTask(cancellationToken);
            var decoder = await BitmapDecoder.CreateAsync(frame).AsTask(cancellationToken);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore).AsTask(cancellationToken);
            using var jpeg = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.9f, global::Windows.Foundation.PropertyType.Single) };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, jpeg, options).AsTask(cancellationToken);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync().AsTask(cancellationToken);
            var bytes = new byte[jpeg.Size];
            using var reader = new DataReader(jpeg.GetInputStreamAt(0));
            await reader.LoadAsync((uint)jpeg.Size).AsTask(cancellationToken);
            reader.ReadBytes(bytes);
            return bytes.Length > 0 ? bytes : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A file Media Foundation can't decode: the form offers an image of the uploader's own instead
            Logger.Warn("no frame of a staged file", ex);
            return null;
        }
    }
}
