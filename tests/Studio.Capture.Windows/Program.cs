using System.Runtime.InteropServices;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.WindowsApp;
using Windows.Media;
using Windows.Media.Editing;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.UI;
using WinRT;

// CI has no camera: a made-up film goes through the real settings, Windows' own encoder and the real stream.
// With a folder as the argument, the segments are kept there.
const int seconds = 9;
// The site names the recording's playlist at the end of a line: a file checked out on Windows has other line ends
if (LivePlaylist.Master.Contains('\r')) throw new InvalidDataException("The master playlist has Windows line ends");
// The microphone's level bar, from a frame of sound as the audio graph gives it
using (var sound = new AudioFrame(3840))
{
    Fill(sound);
    if (Math.Abs(WindowsLiveSource.Peak(sound) - .5) > .01) throw new InvalidDataException($"A level of 0.5 reads as {WindowsLiveSource.Peak(sound)}");
}
var wav = Path.Combine(Path.GetTempPath(), "studio-capture-tone.wav");
WriteTone(wav, seconds);
foreach (var bitrate in new[] { 2500000, 600000 })
{
    var film = new MediaComposition();
    for (int i = 0; i < seconds; i++)
        film.Clips.Add(MediaClip.CreateFromColor(Color.FromArgb(255, (byte)(i * 25), 90, 160), TimeSpan.FromSeconds(1)));
    film.BackgroundAudioTracks.Add(await BackgroundAudioTrack.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(wav)));
    List<LiveFragment> cut = [];
    using var stream = new FragmentStream(cut.Add, cutAtKeyFrames: true);
    using var output = stream.AsRandomAccessStream();
    var job = await new MediaTranscoder { HardwareAccelerationEnabled = false }
        .PrepareMediaStreamSourceTranscodeAsync(film.GenerateMediaStreamSource(), output, WindowsLiveSource.Profile(bitrate));
    if (!job.CanTranscode) throw new InvalidDataException($"Windows refuses the recording settings: {job.FailureReason}");
    await job.TranscodeAsync();
    stream.Complete();

    var lengths = string.Join(", ", cut.Select(f => f.Seconds.ToString("F2")));
    Console.WriteLine($"{bitrate}: segments of {lengths} s, {string.Join(", ", cut.Select(f => f.Media.Length))} bytes");
    if (args is [var folder])
    {
        var kept = Directory.CreateDirectory(Path.Combine(folder, $"{bitrate}")).FullName;
        File.WriteAllBytes(Path.Combine(kept, "init.mp4"), cut[0].Init);
        for (int i = 0; i < cut.Count; i++) File.WriteAllBytes(Path.Combine(kept, $"{i + 1}.m4s"), cut[i].Media);
    }
    if (cut.Count < 4 || cut.Any(f => f.Seconds > 2.6) || Math.Abs(cut.Sum(f => f.Seconds) - seconds) > 0.2)
        throw new InvalidDataException($"Expected a segment about every 2 seconds: {lengths}");
    // The master playlist promises avc1.4D401F and mp4a: a player refuses a picture with another profile
    var init = cut[0].Init;
    int config = init.AsSpan().IndexOf("avcC"u8);
    if (config < 0 || init.AsSpan().IndexOf("mp4a"u8) < 0) throw new InvalidDataException("A track is missing");
    Console.WriteLine($"avc1.{Convert.ToHexString(init, config + 5, 3)}");
    if (init[config + 5] != 0x4D || init[config + 7] > 0x1F) throw new InvalidDataException("Not H.264 Main, level 3.1 or lower");
}

static unsafe void Fill(AudioFrame frame)
{
    using var buffer = frame.LockBuffer(AudioBufferAccessMode.Write);
    using var reference = buffer.CreateReference();
    reference.As<IMemoryBufferByteAccess>().GetBuffer(out var bytes, out var capacity);
    var samples = new Span<float>(bytes, (int)capacity / sizeof(float));
    for (int i = 0; i < samples.Length; i++) samples[i] = i % 2 == 0 ? .5f : -.5f;
}

static void WriteTone(string path, int seconds)
{
    const int rate = 48000;
    int count = rate * seconds;
    using var file = new BinaryWriter(File.Create(path));
    file.Write("RIFF"u8); file.Write(36 + count * 4); file.Write("WAVEfmt "u8); file.Write(16);
    file.Write((short)1); file.Write((short)2); file.Write(rate); file.Write(rate * 4); file.Write((short)4); file.Write((short)16);
    file.Write("data"u8); file.Write(count * 4);
    for (int i = 0; i < count; i++)
    {
        var sample = (short)(8000 * Math.Sin(i * 440 * Math.Tau / rate));
        file.Write(sample);
        file.Write(sample);
    }
}

[ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal unsafe interface IMemoryBufferByteAccess
{
    void GetBuffer(out byte* buffer, out uint capacity);
}
