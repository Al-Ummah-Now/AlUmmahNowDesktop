using System.Buffers.Binary;
using System.Text;

namespace AlUmmahNow.Studio.Live;

/// <summary>Incrementally separates the initialization and complete moof/mdat pairs.
/// Both native muxers may split a box across writes. No recording is kept on disk.</summary>
public sealed class FragmentStream(Action<LiveFragment> emit) : Stream
{
    private readonly MemoryStream box = new(), group = new();
    private byte[]? init;
    private long written;
    private uint video, scale;
    private double duration;
    private bool hasMedia;
    private const int Limit = 24 * 1024 * 1024;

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
    }

    private void ReadFragment(ReadOnlySpan<byte> boxes)
    {
        while (!boxes.IsEmpty)
        {
            var child = Take(ref boxes);
            if (Type(child) != "traf") continue;
            var track = child[8..];
            var header = Find(track, "tfhd");
            if (U32(header, 4) != video) continue;
            uint flags = U32(header, 0);
            int offset = 8 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0);
            uint sampleDuration = (flags & 8) != 0 ? U32(header, offset) : 0;
            while (!track.IsEmpty)
            {
                var run = Take(ref track);
                if (Type(run) != "trun") continue;
                flags = U32(run, 8);
                uint count = U32(run, 12);
                offset = 16 + ((flags & 1) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 4 : 0);
                int stride = 4 * System.Numerics.BitOperations.PopCount(flags & 0xf00);
                if (count > 900) throw new InvalidDataException();
                for (int i = 0; i < count; i++, offset += stride)
                    duration += ((flags & 0x100) != 0 ? U32(run, offset) : sampleDuration) / (double)scale;
            }
        }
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
            if (group.Length + data.Length > Limit) throw new InvalidDataException();
            var type = Type(data);
            group.Write(data);
            box.SetLength(0);
            if (type == "moov")
            {
                ReadMovie(data[8..]);
                init = group.ToArray();
                group.SetLength(0);
            }
            else if (type == "moof")
            {
                hasMedia = false;
                ReadFragment(data[8..]);
            }
            else if (type == "mdat")
            {
                hasMedia = true;
                if (duration >= 1.98) Complete();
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
