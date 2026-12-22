using AlUmmahNow.Studio.WindowsApp;
using Windows.Media.MediaProperties;

var wrong = new List<string>();
void Check(string name, object? actual, object expected)
{
    Console.WriteLine($"{name}: {actual}");
    if (!Equals(actual, expected)) wrong.Add($"{name} is {actual ?? "missing"}, not {expected}");
}

foreach (var rate in new[] { 2500000, 600000 })
{
    var profile = WindowsLiveSource.Profile(rate);
    Check("video profile", profile.Video.ProfileId, H264ProfileIds.Main);
    Check("video bitrate", profile.Video.Bitrate, (uint)rate);
    Check("video width", profile.Video.Width, 1280u);
    Check("video height", profile.Video.Height, 720u);
    Check("frame rate", profile.Video.FrameRate.Numerator, 30u);
    Check("audio rate", profile.Audio.SampleRate, 48000u);
    Check("audio codec", profile.Audio.Subtype, MediaEncodingSubtypes.Aac);
    Check("container", profile.Container.Subtype?.Trim('{', '}').ToLowerInvariant(), "9ba876f1-419f-4b77-a1e0-35959d9d4004");
}
if (wrong.Count > 0) throw new InvalidDataException(string.Join("; ", wrong));
