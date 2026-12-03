using AlUmmahNow.Studio.Timeline;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class WaveformTests
{
    [Fact]
    public void PeaksAreTheLoudestSampleInEachFiftiethOfASecond()
    {
        var acc = new PeakAccumulator();
        var samples = new short[Waveform.SamplesPerPeak * 3];
        samples[10] = 16384;
        samples[Waveform.SamplesPerPeak + 5] = -32768;
        acc.Add(samples);
        Assert.Equal(new[] { 0.5f, 1f, 0f }, acc.Finish());
    }

    [Fact]
    public void BytesSplitAcrossChunksMakeTheSameSamples()
    {
        var samples = new short[] { 100, -200, 3000, -32000, 7 };
        var bytes = samples.SelectMany(s => new[] { (byte)(s & 0xFF), (byte)((s >> 8) & 0xFF) }).ToArray();
        var whole = new PeakAccumulator(1);
        whole.AddBytes(bytes);
        var split = new PeakAccumulator(1);
        split.AddBytes(bytes.AsSpan(0, 3));
        split.AddBytes(bytes.AsSpan(3, 4));
        split.AddBytes(bytes.AsSpan(7));
        Assert.Equal(whole.Finish(), split.Finish());
    }

    [Fact]
    public void APartPeakAtTheEndIsKept()
    {
        var acc = new PeakAccumulator(4);
        acc.Add(new short[] { 0, 0, 0, 0, 8192 });
        Assert.Equal(new[] { 0f, 0.25f }, acc.Finish());
    }

    [Fact]
    public void ABarIsTheLoudestPeakOfTheClipsPartUnderIt()
    {
        // 2 s of file: quiet, then loud from 1 s.
        var peaks = Enumerable.Range(0, 2 * Waveform.PeaksPerSecond).Select(i => i < Waveform.PeaksPerSecond ? 0.1f : 0.9f).ToArray();
        Assert.Equal(new[] { 0.1f, 0.9f }, Waveform.Columns(peaks, 0, 2000, 2));
        // A trimmed clip shows only its part of the file.
        Assert.All(Waveform.Columns(peaks, 1000, 2000, 5), b => Assert.Equal(0.9f, b));
        Assert.All(Waveform.Columns(peaks, 0, 900, 5), b => Assert.Equal(0.1f, b));
    }

    [Fact]
    public void MoreBarsThanPeaksStillReadTheirPeak()
    {
        var peaks = new[] { 0.2f, 0.8f };
        var bars = Waveform.Columns(peaks, 0, 40, 8);
        Assert.Equal(8, bars.Length);
        Assert.All(bars[..4], b => Assert.Equal(0.2f, b));
        Assert.All(bars[4..], b => Assert.Equal(0.8f, b));
    }

    [Fact]
    public void AClipPastTheAudioHasFlatBars()
    {
        Assert.All(Waveform.Columns(new[] { 0.5f }, 5000, 6000, 3), b => Assert.Equal(0f, b));
        Assert.Empty(Waveform.Columns(new[] { 0.5f }, 0, 1000, 0));
        Assert.All(Waveform.Columns(Array.Empty<float>(), 0, 1000, 3), b => Assert.Equal(0f, b));
    }

    [Fact]
    public async Task AFileIsReadOnceForEveryClipAndRedraw()
    {
        var reader = new CountingReader(new[] { 0.5f });
        var cache = new WaveformCache(reader);
        var ready = new TaskCompletionSource<string>();
        cache.Ready += p => ready.TrySetResult(p);
        var path = Path.Combine(Path.GetTempPath(), "aun-wave-" + Guid.NewGuid().ToString("N") + ".mp4");
        File.WriteAllBytes(path, new byte[] { 1 });
        try
        {
            Assert.False(cache.TryGet(path, out _));
            var all = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => cache.Get(path))));
            Assert.Equal(path, await ready.Task);
            Assert.True(cache.TryGet(path, out var peaks));
            Assert.Equal(new[] { 0.5f }, peaks);
            Assert.All(all, p => Assert.Same(peaks, p));
            Assert.Equal(1, reader.Reads);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AChangedFileIsReadAgain()
    {
        var reader = new CountingReader(new[] { 0.5f });
        var cache = new WaveformCache(reader);
        var path = Path.Combine(Path.GetTempPath(), "aun-wave-" + Guid.NewGuid().ToString("N") + ".mp4");
        File.WriteAllBytes(path, new byte[] { 1 });
        try
        {
            await cache.Get(path);
            File.WriteAllBytes(path, new byte[] { 1, 2 });
            await cache.Get(path);
            Assert.Equal(2, reader.Reads);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AFileWithoutAudioOrThatFailsHasNoWaveform()
    {
        var cache = new WaveformCache(new FailingReader());
        Assert.Null(await cache.Get("/nowhere/broken.mp4"));
        Assert.True(cache.TryGet("/nowhere/broken.mp4", out var peaks));
        Assert.Null(peaks);
    }

    private sealed class CountingReader : IAudioPeakReader
    {
        private readonly float[] _peaks;
        private int _reads;

        public CountingReader(float[] peaks) => _peaks = peaks;

        public int Reads => _reads;

        public async Task<float[]?> ReadAsync(string path, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reads);
            await Task.Delay(30, cancellationToken);
            return _peaks;
        }
    }

    private sealed class FailingReader : IAudioPeakReader
    {
        public Task<float[]?> ReadAsync(string path, CancellationToken cancellationToken) => throw new InvalidOperationException("no decoder");
    }
}
