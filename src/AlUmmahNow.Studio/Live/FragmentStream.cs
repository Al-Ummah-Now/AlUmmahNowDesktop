using System.Buffers.Binary;
using System.Text;

namespace AlUmmahNow.Studio.Live;

/// <summary>Incrementally separates the initialization and complete moof/mdat pairs.
/// Both native muxers may split a box across writes. No recording is kept on disk.
/// Every segment must start with a key frame. A muxer that cuts its own two-second fragments there needs no more;
/// with <paramref name="untilKeyFrame"/> a segment stays open until the next fragment starts with one.</summary>
public sealed class FragmentStream(Action<LiveFragment> emit, bool untilKeyFrame = false) : Stream
{
    private readonly MemoryStream box = new(), group = new();
    private byte[]? init;
    private long written;
    private uint video, scale, defaultDuration, defaultFlags;
    private double duration;
    private bool hasMedia;
    private const int Limit = 24 * 1024 * 1024;
    // sample_is_non_sync_sample (ISO/IEC 14496-12)
    private const uint NotKeyFrame = 0x10000;

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
    private static string Type(ReadOnlySpan<byte> bytes) => Encoding.ASCII.GetString(bytes.Slice(4, 4));

    private static ReadOnlySpan<byte> Take(scoped ref ReadOnlySpan<byte> boxes)
    {
        int size = checked((int)U32(boxes, 0));
        if (size < 8 || size > boxes.Length) throw new InvalidDataException();
        var child = boxes[..size];
        boxes = boxes[size..];
        return child;
    }

    private static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> boxes, string name)
    {
        while (!boxes.IsEmpty)
        {
            var child = Take(ref boxes);
            if (Type(child) == name) return child[8..];
        }
        return default;
    }

    private void ReadMovie(ReadOnlySpan<byte> boxes)
    {
        var all = boxes;
        while (!boxes.IsEmpty)
        {
            var child = Take(ref boxes);
            if (Type(child) != "trak") continue;
            var media = Find(child[8..], "mdia");
            if (!Find(media, "hdlr").Slice(8, 4).SequenceEqual("vide"u8)) continue;
            var tk = Find(child[8..], "tkhd");
            var md = Find(media, "mdhd");
            video = U32(tk, tk[0] == 1 ? 20 : 12);
            scale = U32(md, md[0] == 1 ? 20 : 12);
        }
        if (scale == 0) throw new InvalidDataException();
        var defaults = Find(all, "mvex");
        while (!defaults.IsEmpty)
        {
            var child = Take(ref defaults);
            if (Type(child) != "trex" || U32(child, 12) != video) continue;
            defaultDuration = U32(child, 20);
            defaultFlags = U32(child, 28);
        }
    }

    /// <summary>The video length of a fragment, and whether its first picture is a key frame.</summary>
    private (double Seconds, bool Key) ReadFragment(ReadOnlySpan<byte> boxes)
    {
        double seconds = 0;
        bool? key = null;
        while (!boxes.IsEmpty)
        {
            var child = Take(ref boxes);
            if (Type(child) != "traf") continue;
            var track = child[8..];
            var header = Find(track, "tfhd");
            if (U32(header, 4) != video) continue;
            uint flags = U32(header, 0);
            int offset = 8 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0);
            uint sampleDuration = (flags & 8) != 0 ? U32(header, offset) : defaultDuration;
            offset += ((flags & 8) != 0 ? 4 : 0) + ((flags & 16) != 0 ? 4 : 0);
            uint sampleFlags = (flags & 32) != 0 ? U32(header, offset) : defaultFlags;
            while (!track.IsEmpty)
            {
                var run = Take(ref track);
                if (Type(run) != "trun") continue;
                flags = U32(run, 8);
                uint count = U32(run, 12);
                offset = 16 + ((flags & 1) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 4 : 0);
                int stride = 4 * System.Numerics.BitOperations.PopCount(flags & 0xf00);
                if (count > 900) throw new InvalidDataException();
                if (key == null && count > 0)
                {
                    int own = offset + ((flags & 0x100) != 0 ? 4 : 0) + ((flags & 0x200) != 0 ? 4 : 0);
                    uint first = (flags & 4) != 0 ? U32(run, offset - 4) : (flags & 0x400) != 0 ? U32(run, own) : sampleFlags;
                    key = (first & NotKeyFrame) == 0;
                }
                for (int i = 0; i < count; i++, offset += stride)
                    seconds += ((flags & 0x100) != 0 ? U32(run, offset) : sampleDuration) / (double)scale;
            }
        }
        return (seconds, key == true);
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            int size = box.Length < 8 ? 8 : checked((int)U32(box.GetBuffer(), 0));
            if (size < 8 || size > Limit) throw new InvalidDataException();
            int take = Math.Min(size - (int)box.Length, bytes.Length);
            box.Write(bytes[..take]);
            written += take;
            bytes = bytes[take..];
            if (box.Length < 8 || box.Length != U32(box.GetBuffer(), 0)) continue;
            var data = box.GetBuffer().AsSpan(0, (int)box.Length);
            var type = Type(data);
            box.SetLength(0);
            var (seconds, key) = type == "moof" ? ReadFragment(data[8..]) : default;
            if (untilKeyFrame && key && duration >= 1.98) Complete();
            if (group.Length + data.Length > Limit) throw new InvalidDataException();
            group.Write(data);
            if (type == "moov")
            {
                ReadMovie(data[8..]);
                init = group.ToArray();
                group.SetLength(0);
            }
            else if (type == "moof")
            {
                hasMedia = false;
                duration += seconds;
            }
            else if (type == "mdat")
            {
                hasMedia = true;
                if (!untilKeyFrame && duration >= 1.98) Complete();
            }
        }
    }

    public void Complete()
    {
        if (!hasMedia || duration <= 0 || box.Length != 0 || init == null) return;
        emit(new(init, group.ToArray(), duration, DateTimeOffset.UtcNow.AddSeconds(-duration)));
        group.SetLength(0);
        duration = 0;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => written;
    public override long Position { get => written; set { if (value != written) throw new NotSupportedException(); } }
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin == SeekOrigin.Begin ? offset : written + offset;
        return written;
    }
    public override void SetLength(long value) => Position = value;
    public override int Read(byte[] buffer, int offset, int count) => 0;
    public override void Flush() { }
}
