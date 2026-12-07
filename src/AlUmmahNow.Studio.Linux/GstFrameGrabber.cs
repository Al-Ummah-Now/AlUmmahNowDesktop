using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// A frame of a local video as a JPEG, read with GStreamer on a worker thread (the upload form's thumbnail frames). The
/// pipeline prerolls, seeks to the point (accurately, flushing the first frame), prerolls again on the frame there, and
/// writes it: <c>jpegenc snapshot=true</c> ends the stream after one frame.
/// </summary>
public sealed class GstFrameGrabber : IFrameGrabber
{
    private static readonly Logger Logger = Log.For("ui");
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    public Task<byte[]?> FrameAsync(string path, double fraction, int width, CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(path, Math.Clamp(fraction, 0, 1), width, cancellationToken), cancellationToken);

    private static async Task<byte[]?> Read(string path, double fraction, int width, CancellationToken cancellationToken)
    {
        // A fresh directory only this user can open (0700), so no other account can plant a link where the frame is written.
        var dir = Directory.CreateTempSubdirectory("aun-frame-");
        var output = Path.Combine(dir.FullName, "frame.jpg");
        Gst.Element? pipeline = null;
        try
        {
            pipeline = Gst.Functions.ParseLaunch(
                $"filesrc location={VideoPoster.Quote(path)} ! decodebin ! videoconvert ! videoscale ! video/x-raw,width={width},pixel-aspect-ratio=1/1 "
                + $"! jpegenc snapshot=true quality=90 ! filesink location={VideoPoster.Quote(output)}");
            if (pipeline?.GetBus() is not { } bus) return null;
            var until = DateTime.UtcNow + Limit;
            pipeline.SetState(Gst.State.Paused);
            if (!await Wait(bus, Gst.MessageType.AsyncDone, until, cancellationToken)) return null;
            if (fraction > 0 && pipeline.QueryDuration(Gst.Format.Time, out var duration) && duration > 0)
            {
                // Short of the very end, where there may be no frame left to show
                var at = (long)(duration * Math.Min(fraction, 0.98));
                if (pipeline.SeekSimple(Gst.Format.Time, Gst.SeekFlags.Flush | Gst.SeekFlags.Accurate, at)
                    && !await Wait(bus, Gst.MessageType.AsyncDone, until, cancellationToken))
                {
                    return null;
                }
            }

            pipeline.SetState(Gst.State.Playing);
            if (!await Wait(bus, Gst.MessageType.Eos, until, cancellationToken)) return null;
            pipeline.SetState(Gst.State.Null);
            pipeline = null;
            return File.Exists(output) && new FileInfo(output).Length > 0 ? await File.ReadAllBytesAsync(output, cancellationToken) : null;
        }
        catch (Exception ex) when (ex is GLib.GException or IOException or InvalidOperationException)
        {
            Logger.Warn("no frame of a staged file", ex);
            return null;
        }
        finally
        {
            pipeline?.SetState(Gst.State.Null);
            try
            {
                dir.Delete(true);
            }
            catch (IOException)
            {
                // A private temporary folder left behind is harmless.
            }
        }
    }

    /// <summary>Until the message comes (true), an error, the time limit or a cancel (false).</summary>
    private static async Task<bool> Wait(Gst.Bus bus, Gst.MessageType wanted, DateTime until, CancellationToken cancellationToken)
    {
        while (DateTime.UtcNow < until && !cancellationToken.IsCancellationRequested)
        {
            var message = bus.PopFiltered(wanted | Gst.MessageType.Error);
            if (message?.Type == Gst.MessageType.Error) return false;
            if (message?.Type == wanted) return true;
            await Task.Delay(30, CancellationToken.None);
        }

        return false;
    }
}
