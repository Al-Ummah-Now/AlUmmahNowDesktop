using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.WindowsApp;
using Windows.Media.Editing;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.UI;

// CI has no camera: a made-up film goes through the real settings, Windows' own encoder and the real stream.
// With a folder as the argument, the segments are kept there.
const int seconds = 9;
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
