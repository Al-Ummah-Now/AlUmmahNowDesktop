using System.Globalization;
using System.Text;

namespace AlUmmahNow.Studio.Live;

public sealed record LiveFragment(byte[] Init, byte[] Media, double Seconds, DateTimeOffset Start);
internal sealed record Segment(long Number, int Run, int Bitrate, LiveFragment Fragment);

internal sealed class LivePlaylist(bool resumed)
{
    // The site finds the media playlist by the end of its line, to name the recording's instead. A build on Windows
    // would write that line with another end.
    public static readonly string Master = """
        #EXTM3U
        #EXT-X-VERSION:7
        #EXT-X-INDEPENDENT-SEGMENTS
        #EXT-X-STREAM-INF:BANDWIDTH=3278000,AVERAGE-BANDWIDTH=2628000,CODECS="avc1.4D401F,mp4a.40.2",RESOLUTION=1280x720,FRAME-RATE=30.000
        720/index.m3u8

        """.ReplaceLineEndings("\n");

    // Retain metadata only. A gap in filenames must not advance the media sequence.
    private readonly Queue<(string Map, bool Gap, double Seconds, string Text)> entries = new();
    private long? last = resumed ? -1 : null;
    private long sequence;
    private int discontinuities;

    public void Add(Segment item, string map)
    {
        if (entries.Count == 0) sequence = item.Number;
        var f = item.Fragment;
        var text = FormattableString.Invariant($"#EXT-X-PROGRAM-DATE-TIME:{f.Start.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}\n#EXTINF:{f.Seconds:F3},\nseg_{item.Number}.m4s\n");
        entries.Enqueue((map, last.HasValue && last + 1 != item.Number, f.Seconds, text));
        last = item.Number;
        if (entries.Count > 6)
        {
            sequence++;
            if (entries.Dequeue().Gap) discontinuities++;
        }
    }

    public override string ToString()
    {
        var b = new StringBuilder("#EXTM3U\n#EXT-X-VERSION:7\n");
        // No listed segment may round to more than this
        int longest = (int)entries.Select(e => Math.Round(e.Seconds, MidpointRounding.AwayFromZero)).Append(2).Max();
        b.Append(CultureInfo.InvariantCulture, $"#EXT-X-TARGETDURATION:{longest}\n");
        b.Append(CultureInfo.InvariantCulture, $"#EXT-X-MEDIA-SEQUENCE:{sequence}\n#EXT-X-DISCONTINUITY-SEQUENCE:{discontinuities}\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        string? map = null;
        foreach (var entry in entries)
        {
            if (entry.Gap) b.Append("#EXT-X-DISCONTINUITY\n");
            if (entry.Map != map) b.Append($"#EXT-X-MAP:URI=\"{entry.Map}\"\n");
            map = entry.Map;
            b.Append(entry.Text);
        }
        return b.ToString();
    }
}

internal sealed class LiveBitrate
{
    private static readonly int[] Rates = [2500000, 1800000, 1300000, 900000, 600000];
    private int step, calm;
    public int Current => Rates[step];

    public void Sent(Segment segment, double took, double waiting)
    {
        // A restarted encoder leaves a last segment of a few frames: the answer alone takes longer than it lasts.
        // Judged by its own length, each restart asked for the next one.
        double due = Math.Max(segment.Fragment.Seconds, 2);
        if (took > due && segment.Bitrate <= Current)
            step = Math.Min(step + 1, Rates.Length - 1);
        if (waiting >= 4 || took >= due / 2) calm = 0;
        else if (++calm >= 15)
        {
            step = Math.Max(step - 1, 0);
            calm = 0;
        }
    }
}
