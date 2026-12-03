using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.Studio.Timeline;

/// <summary>
/// Reads a file's audio as peaks (<see cref="Waveform"/>): the platform decodes it to 16-bit mono at
/// <see cref="Waveform.SampleRate"/> and feeds a <see cref="PeakAccumulator"/>. Null when the file has no audio or
/// can't be decoded.
/// </summary>
public interface IAudioPeakReader
{
    Task<float[]?> ReadAsync(string path, CancellationToken cancellationToken);
}

/// <summary>A clip's waveform: the loudest sample in each fiftieth of a second of its file, from 0 to 1.</summary>
public static class Waveform
{
    public const int PeaksPerSecond = 50;

    /// <summary>The rate audio is decoded at: it keeps speech's loudness and reads an hour in a few seconds.</summary>
    public const int SampleRate = 8000;

    public const int SamplesPerPeak = SampleRate / PeaksPerSecond;

    /// <summary>
    /// The heights of <paramref name="columns"/> bars across a clip that plays <paramref name="inMs"/> to
    /// <paramref name="outMs"/> of its file: each is the loudest peak under its bar.
    /// </summary>
    public static float[] Columns(IReadOnlyList<float> peaks, long inMs, long outMs, int columns)
    {
        var bars = new float[Math.Max(0, columns)];
        if (columns <= 0 || outMs <= inMs || peaks.Count == 0) return bars;
        var msPerBar = (outMs - inMs) / (double)columns;
        for (var i = 0; i < columns; i++)
        {
            var from = Math.Max(0, (int)Math.Floor((inMs + (i * msPerBar)) * PeaksPerSecond / 1000));
            var to = Math.Min(peaks.Count, Math.Max(from + 1, (int)Math.Ceiling((inMs + ((i + 1) * msPerBar)) * PeaksPerSecond / 1000)));
            for (var p = from; p < to; p++) bars[i] = Math.Max(bars[i], peaks[p]);
        }

        return bars;
    }
}

/// <summary>Turns 16-bit mono samples into <see cref="Waveform"/> peaks as they stream in, chunk by chunk.</summary>
public sealed class PeakAccumulator
{
    private readonly List<float> _peaks = new();
    private readonly int _samplesPerPeak;
    private int _count;
    private int _loudest;
    private int? _oddByte;

    public PeakAccumulator(int samplesPerPeak = Waveform.SamplesPerPeak) => _samplesPerPeak = Math.Max(1, samplesPerPeak);

    public void Add(ReadOnlySpan<short> samples)
    {
        foreach (var s in samples)
        {
            var level = s == short.MinValue ? 32768 : Math.Abs((int)s);
            if (level > _loudest) _loudest = level;
            if (++_count < _samplesPerPeak) continue;
            _peaks.Add(_loudest / 32768f);
            _count = 0;
            _loudest = 0;
        }
    }

    /// <summary>Little-endian samples as raw bytes; a sample split across two chunks is joined.</summary>
    public void AddBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        if (_oddByte is { } low)
        {
            Add(new[] { (short)(low | (bytes[0] << 8)) });
            bytes = bytes[1..];
            _oddByte = null;
        }

        var whole = bytes.Length & ~1;
        if (BitConverter.IsLittleEndian)
        {
            Add(MemoryMarshal.Cast<byte, short>(bytes[..whole]));
        }
        else
        {
            var samples = new short[whole / 2];
            for (var i = 0; i < samples.Length; i++) samples[i] = (short)(bytes[2 * i] | (bytes[(2 * i) + 1] << 8));
            Add(samples);
        }

        if (whole < bytes.Length) _oddByte = bytes[whole];
    }

    /// <summary>The peaks so far, with the last part-filled one.</summary>
    public float[] Finish()
    {
        if (_count > 0) _peaks.Add(_loudest / 32768f);
        _count = 0;
        _loudest = 0;
        return _peaks.ToArray();
    }
}

/// <summary>
/// Each file's peaks, read once: the first ask starts the read, every later ask (another clip of the same file, a
/// redraw) gets the same result. A changed file (new size or time) is read again.
/// </summary>
public sealed class WaveformCache
{
    private static readonly Logger Logger = Log.For("editor");
    private readonly IAudioPeakReader _reader;
    private readonly ConcurrentDictionary<string, Lazy<Task<float[]?>>> _reads = new(StringComparer.Ordinal);

    public WaveformCache(IAudioPeakReader reader) => _reader = reader;

    /// <summary>A file's peaks are in (raised on a worker thread): redraw.</summary>
    public event Action<string>? Ready;

    /// <summary>
    /// True with the peaks (null: the file has no audio) once they are read; false while they are being read, and the
    /// first call starts the read.
    /// </summary>
    public bool TryGet(string path, out float[]? peaks)
    {
        var read = Get(path);
        peaks = read.IsCompletedSuccessfully ? read.Result : null;
        return read.IsCompleted;
    }

    public Task<float[]?> Get(string path) => _reads.GetOrAdd(Key(path), _ => new Lazy<Task<float[]?>>(() => Start(path))).Value;

    private Task<float[]?> Start(string path)
    {
        var read = ReadAsync(path);
        // Raised once the read is complete, so a redraw it causes finds the peaks.
        _ = read.ContinueWith(_ => Ready?.Invoke(path), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return read;
    }

    private async Task<float[]?> ReadAsync(string path)
    {
        float[]? peaks = null;
        try
        {
            peaks = await Task.Run(() => _reader.ReadAsync(path, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The lane then shows the clip without a waveform.
            Logger.Warn("no waveform for a clip", ex);
        }

        return peaks;
    }

    private static string Key(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? path + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks : path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return path;
        }
    }
}
