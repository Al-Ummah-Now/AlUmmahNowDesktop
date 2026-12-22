using System.Buffers.Binary;
using System.Numerics;

namespace AlUmmahNow.Studio.Live;

/// <summary>Rebuilds a muxer's fragments into segments that start with a key frame. Media Foundation cuts a fragment
/// about every third of a second wherever the key frame falls, points into the whole file and gives no start times.
/// A live segment must start with a key frame and stand alone, so each one gets its own moof here.</summary>
internal sealed class KeyFrameSegments(Action<byte[], double> emit)
{
    private sealed class Track(uint id, uint scale)
    {
        public uint Id => id;
        public uint Scale => scale;
        public uint Duration, Size, Flags;
        public ulong Start;
        public List<Sample> Samples { get; } = [];
        public ulong Length => Samples.Aggregate(0ul, (sum, s) => sum + s.Duration);
    }
    private readonly record struct Sample(uint Duration, uint Flags, int Shift, byte[] Data);
    private readonly record struct Pending(Track Track, uint Duration, uint Size, uint Flags, int Shift, long At);

    // sample_is_non_sync_sample (ISO/IEC 14496-12)
    private const uint NotKeyFrame = 0x10000;
    // An encoder asked for a key frame every 2 seconds may be a few frames early: waiting for the next one doubles the delay
    private const double Shortest = 1.5;
    // A whole AAC-LC frame of two silent channels
    private static readonly byte[] Silence = [0x21, 0x00, 0x49, 0x90, 0x02, 0x19, 0x00, 0x23, 0x80];
    public double SilentUntil;
    private readonly List<Track> tracks = [];
    private readonly List<Pending> pending = [];
    private Track? video;
    private uint sequence;
    private long held;

    public void ReadMovie(ReadOnlySpan<byte> movie)
    {
        var boxes = movie;
        while (!boxes.IsEmpty)
        {
            var child = Mp4.Take(ref boxes);
            if (Mp4.Type(child) != "trak") continue;
            var media = Mp4.Find(child[8..], "mdia");
            var tk = Mp4.Find(child[8..], "tkhd");
            var md = Mp4.Find(media, "mdhd");
            var track = new Track(Mp4.U32(tk, tk[0] == 1 ? 20 : 12), Mp4.U32(md, md[0] == 1 ? 20 : 12));
            if (track.Scale == 0) throw new InvalidDataException();
            tracks.Add(track);
            if (Mp4.Find(media, "hdlr").Slice(8, 4).SequenceEqual("vide"u8)) video = track;
        }
        if (video == null) throw new InvalidDataException();
        boxes = Mp4.Find(movie, "mvex");
        while (!boxes.IsEmpty)
        {
            var child = Mp4.Take(ref boxes);
            if (Mp4.Type(child) != "trex") continue;
            var track = Find(Mp4.U32(child, 12));
            (track.Duration, track.Size, track.Flags) = (Mp4.U32(child, 20), Mp4.U32(child, 24), Mp4.U32(child, 28));
        }
    }

    private Track Find(uint id) => tracks.Find(t => t.Id == id) ?? throw new InvalidDataException();

    /// <param name="start">Where the moof began in the file.</param>
    public void ReadFragment(ReadOnlySpan<byte> boxes, long start)
    {
        pending.Clear();
        while (!boxes.IsEmpty)
        {
            var child = Mp4.Take(ref boxes);
            if (Mp4.Type(child) != "traf") continue;
            var runs = child[8..];
            var header = Mp4.Find(runs, "tfhd");
            uint flags = Mp4.U32(header, 0);
            var track = Find(Mp4.U32(header, 4));
            int offset = 8;
            long origin = start;
            if ((flags & 1) != 0) { origin = BinaryPrimitives.ReadInt64BigEndian(header[offset..]); offset += 8; }
            if ((flags & 2) != 0) offset += 4;
            uint duration = Next(header, 8, track.Duration), size = Next(header, 16, track.Size), sampleFlags = Next(header, 32, track.Flags);
            while (!runs.IsEmpty)
            {
                var run = Mp4.Take(ref runs);
                if (Mp4.Type(run) != "trun") continue;
                flags = Mp4.U32(run, 8);
                uint count = Mp4.U32(run, 12);
                // Without an offset the data's place depends on the run before: no muxer we use does that
                if (count > 900 || (flags & 1) == 0) throw new InvalidDataException();
                long at = origin + (int)Mp4.U32(run, 16);
                offset = 20;
                uint? first = (flags & 4) != 0 ? Next(run, 4, 0) : null;
                for (int i = 0; i < count; i++)
                {
                    uint length = Next(run, 0x100, duration), bytes = Next(run, 0x200, size), own = Next(run, 0x400, sampleFlags);
                    int shift = (int)Next(run, 0x800, 0);
                    pending.Add(new(track, length, bytes, i == 0 ? first ?? own : own, shift, at));
                    at += bytes;
                }
            }

            uint Next(ReadOnlySpan<byte> box, uint flag, uint otherwise)
            {
                if ((flags & flag) == 0) return otherwise;
                offset += 4;
                return Mp4.U32(box, offset - 4);
            }
        }
    }

    /// <param name="start">Where the data, after the mdat header, began in the file.</param>
    public void ReadData(ReadOnlySpan<byte> data, long start)
    {
        // Sound first, so that what belongs before a key frame is here when that frame closes the segment
        foreach (var next in pending.OrderBy(p => p.Track == video))
        {
            long at = next.At - start;
            if (at < 0 || at + next.Size > data.Length) throw new InvalidDataException();
            if (next.Track == video && (next.Flags & NotKeyFrame) == 0 && Seconds >= Shortest) Close(all: false);
            bool silent = next.Track != video
                && (next.Track.Start + next.Track.Length) / (double)next.Track.Scale < Volatile.Read(ref SilentUntil);
            var bytes = silent ? Silence : data.Slice((int)at, (int)next.Size).ToArray();
            next.Track.Samples.Add(new(next.Duration, next.Flags, next.Shift, bytes));
            held += bytes.Length;
        }
        pending.Clear();
        if (held > FragmentStream.Limit) throw new InvalidDataException();
    }

    private double Seconds => video!.Length / (double)video.Scale;

    public void Complete()
    {
        if (video?.Samples.Count > 0) Close(all: true);
    }

    private void Close(bool all)
    {
        double seconds = Seconds, end = (video!.Start + video.Length) / (double)video.Scale;
        var parts = tracks.Select(track => (Track: track, Count: all || track == video ? track.Samples.Count : Before(track, end)))
            .Where(p => p.Count > 0).ToArray();
        // mfhd 16, and for each track: traf 8, tfhd 16, tfdt 20, trun 20 and 16 for each sample
        int head = 8 + 16 + parts.Sum(p => 64 + 16 * p.Count);
        int body = 8 + parts.Sum(p => p.Track.Samples.Take(p.Count).Sum(s => s.Data.Length));
        var result = new byte[head + body];
        int at = 0, data = head + 8;
        Box(head, "moof"u8);
        Box(16, "mfhd"u8);
        Put(0);
        Put(++sequence);
        foreach (var (track, count) in parts)
        {
            var samples = track.Samples.GetRange(0, count);
            Box(64 + 16 * count, "traf"u8);
            Box(16, "tfhd"u8);
            Put(0x20000); // data offsets count from this moof
            Put(track.Id);
            Box(20, "tfdt"u8);
            Put(0x01000000);
            Put((uint)(track.Start >> 32));
            Put((uint)track.Start);
            Box(20 + 16 * count, "trun"u8);
            Put(0x01000f01);
            Put((uint)count);
            Put((uint)data);
            foreach (var sample in samples)
            {
                Put(sample.Duration);
                Put((uint)sample.Data.Length);
                Put(sample.Flags);
                Put((uint)sample.Shift);
                sample.Data.CopyTo(result, data);
                data += sample.Data.Length;
                track.Start += sample.Duration;
            }
            track.Samples.RemoveRange(0, count);
        }
        Box(body, "mdat"u8);
        held -= body - 8;
        emit(result, seconds);

        void Put(uint value)
        {
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(at), value);
            at += 4;
        }
        void Box(int size, ReadOnlySpan<byte> type)
        {
            Put((uint)size);
            type.CopyTo(result.AsSpan(at));
            at += 4;
        }
    }

    private static int Before(Track track, double end)
    {
        ulong time = track.Start;
        int count = 0;
        while (count < track.Samples.Count && time / (double)track.Scale < end) time += track.Samples[count++].Duration;
        return count;
    }
}
