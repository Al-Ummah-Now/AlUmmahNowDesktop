using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Timeline;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// A clip's waveform (<see cref="Waveform"/>) from its file's audio, decoded with GStreamer to 16-bit mono at
/// <see cref="Waveform.SampleRate"/> in a private folder and read once. Null when the file has no audio or GStreamer
/// can't decode it.
/// </summary>
public sealed class GstAudioPeaks : IAudioPeakReader
{
    private static readonly Logger Logger = Log.For("editor");

    /// <summary>Decoding an hour of audio takes seconds; a file that takes longer is given up on.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    public async Task<float[]?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        // A fresh directory only this user can open (0700), so no other account can plant a link where the audio goes.
        var dir = Directory.CreateTempSubdirectory("aun-wave-");
        var raw = Path.Combine(dir.FullName, "audio.raw");
        Gst.Element? pipeline = null;
        try
        {
            pipeline = Gst.Functions.ParseLaunch(
                $"filesrc location={VideoPoster.Quote(path)} ! decodebin ! audioconvert ! audioresample "
                + $"! audio/x-raw,format=S16LE,channels=1,rate={Waveform.SampleRate} ! filesink location={VideoPoster.Quote(raw)}");
            if (pipeline?.GetBus() is not { } bus) return null;
            pipeline.SetState(Gst.State.Playing);
            var until = DateTime.UtcNow + Limit;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A file without audio leaves decodebin's pads unlinked: an error, and no waveform.
                var message = bus.PopFiltered(Gst.MessageType.Eos | Gst.MessageType.Error);
                if (message?.Type == Gst.MessageType.Error) return null;
                if (message?.Type == Gst.MessageType.Eos) break;
                if (DateTime.UtcNow > until) return null;
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }

            pipeline.SetState(Gst.State.Null);
            pipeline = null;
            if (!File.Exists(raw)) return null;
            var peaks = new PeakAccumulator();
            var buffer = new byte[64 * 1024];
            await using var stream = File.OpenRead(raw);
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0) peaks.AddBytes(buffer.AsSpan(0, read));
            return peaks.Finish();
        }
        catch (Exception ex) when (ex is GLib.GException or IOException or InvalidOperationException)
        {
            Logger.Warn("no waveform for a clip", ex);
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
}
