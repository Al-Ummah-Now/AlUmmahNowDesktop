using System.Buffers.Binary;
using System.Text;

namespace AlUmmahNow.Studio.Live;

internal static class Mp4
{
    public static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
    public static string Type(ReadOnlySpan<byte> bytes) => Encoding.ASCII.GetString(bytes.Slice(4, 4));

    public static ReadOnlySpan<byte> Take(scoped ref ReadOnlySpan<byte> boxes)
    {
        int size = checked((int)U32(boxes, 0));
        if (size < 8 || size > boxes.Length) throw new InvalidDataException();
        var child = boxes[..size];
        boxes = boxes[size..];
        return child;
    }

    public static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> boxes, string name)
    {
        while (!boxes.IsEmpty)
        {
            var child = Take(ref boxes);
            if (Type(child) == name) return child[8..];
        }
        return default;
    }
}

/// <summary>Incrementally separates the initialization and complete moof/mdat pairs.
/// Both native muxers may split a box across writes. No recording is kept on disk.
/// Every segment must start with a key frame. A muxer that cuts its own two-second fragments there needs no more;
/// with <paramref name="cutAtKeyFrames"/> the segments are rebuilt by <see cref="KeyFrameSegments"/>.</summary>
public sealed class FragmentStream : Stream
{
    private readonly Action<LiveFragment> emit;
    private readonly KeyFrameSegments? segments;
    private readonly MemoryStream box = new(), group = new();
    private byte[]? init;
    private long written, position;
    private uint video, scale, defaultDuration;
    private double duration;
    private bool hasMedia, hasSound;
    internal const int Limit = 24 * 1024 * 1024;

    /// <summary>With <c>cutAtKeyFrames</c>: sound that was recorded before this many seconds of the recording is replaced
    /// with silence, also when it is still on its way through the encoder. Infinity while muted.</summary>
    public double SilentUntil { set => Volatile.Write(ref segments!.SilentUntil, value); }

    public FragmentStream(Action<LiveFragment> emit, bool cutAtKeyFrames = false)
    {
        this.emit = emit;
        if (cutAtKeyFrames) segments = new(Emit);
    }

    private void Emit(byte[] media, double seconds) =>
        emit(new(init!, media, seconds, DateTimeOffset.UtcNow.AddSeconds(-seconds)));

    private void ReadMovie(ReadOnlySpan<byte> boxes)
    {
        var all = boxes;
        while (!boxes.IsEmpty)
        {
            var child = Mp4.Take(ref boxes);
            if (Mp4.Type(child) != "trak") continue;
            var media = Mp4.Find(child[8..], "mdia");
            var kind = Mp4.Find(media, "hdlr").Slice(8, 4);
            hasSound |= kind.SequenceEqual("soun"u8);
            if (!kind.SequenceEqual("vide"u8)) continue;
            var tk = Mp4.Find(child[8..], "tkhd");
            var md = Mp4.Find(media, "mdhd");
            video = Mp4.U32(tk, tk[0] == 1 ? 20 : 12);
            scale = Mp4.U32(md, md[0] == 1 ? 20 : 12);
        }
        if (scale == 0) throw new InvalidDataException();
        var defaults = Mp4.Find(all, "mvex");
        while (!defaults.IsEmpty)
        {
            var child = Mp4.Take(ref defaults);
            if (Mp4.Type(child) != "trex" || Mp4.U32(child, 12) != video) continue;
            defaultDuration = Mp4.U32(child, 20);
        }
    }

    /// <summary>The video length of a fragment.</summary>
    private double ReadFragment(ReadOnlySpan<byte> boxes)
    {
        double seconds = 0;
        while (!boxes.IsEmpty)
        {
            var child = Mp4.Take(ref boxes);
            if (Mp4.Type(child) != "traf") continue;
            var track = child[8..];
            var header = Mp4.Find(track, "tfhd");
            if (Mp4.U32(header, 4) != video) continue;
            uint flags = Mp4.U32(header, 0);
            int offset = 8 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0);
            uint sampleDuration = (flags & 8) != 0 ? Mp4.U32(header, offset) : defaultDuration;
            while (!track.IsEmpty)
            {
                var run = Mp4.Take(ref track);
                if (Mp4.Type(run) != "trun") continue;
                flags = Mp4.U32(run, 8);
                uint count = Mp4.U32(run, 12);
                offset = 16 + ((flags & 1) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 4 : 0);
                int stride = 4 * System.Numerics.BitOperations.PopCount(flags & 0xf00);
                if (count > 900) throw new InvalidDataException();
                for (int i = 0; i < count; i++, offset += stride)
                    seconds += ((flags & 0x100) != 0 ? Mp4.U32(run, offset) : sampleDuration) / (double)scale;
            }
        }
        return seconds;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> bytes)
    {
        // Windows ends a recording by writing its length into the header, which is already on its way
        int again = (int)Math.Min(written - position, bytes.Length);
        position += again;
        bytes = bytes[again..];
        while (!bytes.IsEmpty)
        {
            int size = box.Length < 8 ? 8 : checked((int)Mp4.U32(box.GetBuffer(), 0));
            if (size < 8 || size > Limit) throw new InvalidDataException();
            int take = Math.Min(size - (int)box.Length, bytes.Length);
            box.Write(bytes[..take]);
            position = written += take;
            bytes = bytes[take..];
            if (box.Length < 8 || box.Length != Mp4.U32(box.GetBuffer(), 0)) continue;
            var data = box.GetBuffer().AsSpan(0, (int)box.Length);
            var type = Mp4.Type(data);
            box.SetLength(0);
            if (segments != null)
            {
                Rebuild(type, data);
                continue;
            }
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
                duration += ReadFragment(data[8..]);
            }
            else if (type == "mdat")
            {
                hasMedia = true;
                if (duration >= 1.98) Complete();
            }
        }
    }

    private void Rebuild(string type, ReadOnlySpan<byte> data)
    {
        long body = written - data.Length + 8;
        if (type is "ftyp" or "moov") group.Write(data);
        if (type == "moov")
        {
            segments!.ReadMovie(data[8..]);
            init = group.ToArray();
        }
        else if (type == "moof") segments!.ReadFragment(data[8..], body - 8);
        else if (type == "mdat") segments!.ReadData(data[8..], body);
    }

    public void Complete()
    {
        if (segments != null)
        {
            segments.Complete();
            return;
        }
        if (!hasMedia || duration <= 0 || box.Length != 0 || init == null) return;
        // An encoder stopped before its first sound writes a movie of pictures only. A player that was promised
        // both stops for good at such a segment; its few frames are not worth that.
        if (hasSound) Emit(group.ToArray(), duration);
        group.SetLength(0);
        duration = 0;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => written;
    public override long Position
    {
        get => position;
        set
        {
            // What was sent cannot change, and a box still being read must not
            if (value < 0 || value > written || value < written && value >= written - box.Length) throw new NotSupportedException();
            position = value;
        }
    }
    public override long Seek(long offset, SeekOrigin origin) => Position = offset + origin switch
    {
        SeekOrigin.Begin => 0,
        SeekOrigin.Current => position,
        _ => written
    };
    public override void SetLength(long value) { if (value != written) throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => 0;
    public override void Flush() { }
}
