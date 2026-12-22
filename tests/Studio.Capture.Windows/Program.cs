using AlUmmahNow.Studio.WindowsApp;
using Windows.Media.MediaProperties;

foreach (int rate in new[] { 2500000, 600000 })
{
    var p = WindowsLiveSource.Profile(rate);
    if (p.Video.ProfileId != H264ProfileIds.Main || p.Video.Bitrate != rate ||
        p.Video.Width != 1280 || p.Video.Height != 720 || p.Video.FrameRate.Numerator != 30 ||
        p.Audio.SampleRate != 48000 || p.Audio.Subtype != MediaEncodingSubtypes.Aac ||
        Guid.Parse(p.Container.Subtype) != new Guid("9ba876f1-419f-4b77-a1e0-35959d9d4004"))
        throw new InvalidDataException();
}
