using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Timeline;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// A clip's waveform (<see cref="Waveform"/>) from its file's audio: Media Foundation transcodes it to a 16-bit mono WAV
/// at <see cref="Waveform.SampleRate"/> in a private folder, read once. Null when the file has no audio or can't be
/// decoded.
/// </summary>
internal sealed class TranscoderAudioPeaks : IAudioPeakReader
{
    private static readonly Logger Logger = Log.For("editor");

    public async Task<float[]?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var dir = Directory.CreateTempSubdirectory("aun-wave-");
        try
        {
            var input = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path)).AsTask(cancellationToken).ConfigureAwait(false);
            var folder = await StorageFolder.GetFolderFromPathAsync(dir.FullName).AsTask(cancellationToken).ConfigureAwait(false);
            var output = await folder.CreateFileAsync("audio.wav", CreationCollisionOption.ReplaceExisting).AsTask(cancellationToken).ConfigureAwait(false);
            var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
            profile.Audio = AudioEncodingProperties.CreatePcm(Waveform.SampleRate, 1, 16);
            var prepared = await new MediaTranscoder().PrepareFileTranscodeAsync(input, output, profile).AsTask(cancellationToken).ConfigureAwait(false);
            // A file without audio can't become a WAV: no waveform.
            if (!prepared.CanTranscode) return null;
            await prepared.TranscodeAsync().AsTask(cancellationToken).ConfigureAwait(false);
            return await ReadWavAsync(output.Path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Logger.Warn("no waveform for a clip", ex);
            return null;
        }
        finally
        {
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

    /// <summary>The samples of a PCM WAV's data chunk, as peaks.</summary>
    private static async Task<float[]?> ReadWavAsync(string wav, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(wav);
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        string Id() => System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4));
        if (stream.Length < 12 || Id() != "RIFF") return null;
        reader.ReadInt32();
        if (Id() != "WAVE") return null;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = Id();
            var size = reader.ReadUInt32();
            if (id != "data")
            {
                stream.Seek(size + (size & 1), SeekOrigin.Current);
                continue;
            }

            var peaks = new PeakAccumulator();
            var buffer = new byte[64 * 1024];
            var left = Math.Min(size, stream.Length - stream.Position);
            while (left > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                peaks.AddBytes(buffer.AsSpan(0, read));
                left -= read;
            }

            return peaks.Finish();
        }

        return null;
    }
}
