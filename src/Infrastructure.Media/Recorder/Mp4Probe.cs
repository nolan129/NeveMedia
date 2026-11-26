using System.Buffers.Binary;
using System.Text;

namespace NeveMedia.Infrastructure.Media.Recorder;

public sealed record Mp4Info(long DurationUs, long SizeBytes, bool Fragmented);

/// <summary>Bounded ISO BMFF metadata probe; mdat is never loaded into RAM.</summary>
public static class Mp4Probe
{
    private sealed record Box(string Type, int Start, int Length);
    private sealed record Track(uint Id, uint Timescale, ulong Duration, bool Video);
    public static Mp4Info Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long size = stream.Length;
        byte[]? moov = null;
        bool ftyp = false, media = false, fragmented = false;
        var fragments = new List<(long Offset, int Size)>();
        Span<byte> header = stackalloc byte[16];
        while (stream.Position < size)
        {
            long start = stream.Position;
            stream.ReadExactly(header[..8]);
            ulong length = U32(header, 0);
            string type = Encoding.ASCII.GetString(header[4..8]);
            int headerSize = 8;
            if (length == 1) { stream.ReadExactly(header[8..16]); length = U64(header, 8); headerSize = 16; }
            if (length == 0) length = (ulong)(size - start);
            if (length < (uint)headerSize || length > (ulong)(size - start)) throw new InvalidDataException("Truncated MP4 box");
            long bodyLength = (long)length - headerSize;
            if (type == "ftyp") ftyp = bodyLength >= 8;
            if (type == "mdat") media |= bodyLength > 0;
            if (type is "moov" or "moof")
            {
                if (bodyLength > 16 * 1024 * 1024) throw new InvalidDataException("MP4 metadata exceeds 16 MiB bound");
                if (type == "moov") { moov = new byte[(int)bodyLength]; stream.ReadExactly(moov); }
                else
                {
                    if (fragments.Count >= 1_000_000) throw new InvalidDataException("Too many fragments");
                    fragmented = true; fragments.Add((stream.Position, (int)bodyLength));
                }
            }
            stream.Position = checked(start + (long)length);
        }
        if (!ftyp || !media || moov is null) throw new InvalidDataException("Missing MP4 header, tracks or media");
        var tracks = new List<Track>();
        var defaults = new Dictionary<uint, uint>();
        foreach (var box in Boxes(moov))
        {
            var body = moov.AsSpan(box.Start, box.Length);
            if (box.Type == "trak") tracks.Add(ReadTrack(body.ToArray()));
            if (box.Type == "mvex")
                foreach (var child in Boxes(body.ToArray()).Where(b => b.Type == "trex"))
                {
                    var data = body.Slice(child.Start, child.Length);
                    defaults[U32(data, 4)] = U32(data, 12);
                }
        }
        var video = tracks.FirstOrDefault(t => t.Video && t.Timescale != 0)
            ?? throw new InvalidDataException("No video track with a valid timebase");
        ulong duration = video.Duration;
        foreach (var fragment in fragments)
        {
            stream.Position = fragment.Offset;
            byte[] bytes = new byte[fragment.Size]; stream.ReadExactly(bytes);
            foreach (var traf in Boxes(bytes).Where(b => b.Type == "traf"))
            {
                var data = bytes.AsSpan(traf.Start, traf.Length).ToArray();
                var children = Boxes(data).ToList();
                var tfhd = children.FirstOrDefault(b => b.Type == "tfhd") ?? throw new InvalidDataException("Missing tfhd");
                var tf = data.AsSpan(tfhd.Start, tfhd.Length);
                if (U32(tf, 4) != video.Id) continue;
                uint flags = U32(tf, 0) & 0xFFFFFF;
                int cursor = 8 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0);
                uint defaultDuration = (flags & 8) != 0 ? U32(tf, cursor) : defaults.GetValueOrDefault(video.Id);
                ulong end = duration;
                if (children.FirstOrDefault(b => b.Type == "tfdt") is { } tfdt)
                {
                    var dt = data.AsSpan(tfdt.Start, tfdt.Length);
                    end = dt[0] == 1 ? U64(dt, 4) : U32(dt, 4);
                }
                foreach (var trun in children.Where(b => b.Type == "trun"))
                {
                    var run = data.AsSpan(trun.Start, trun.Length);
                    uint runFlags = U32(run, 0) & 0xFFFFFF, samples = U32(run, 4);
                    int pos = 8 + ((runFlags & 1) != 0 ? 4 : 0) + ((runFlags & 4) != 0 ? 4 : 0);
                    int stride = ((runFlags & 0x100) != 0 ? 4 : 0) + ((runFlags & 0x200) != 0 ? 4 : 0) +
                        ((runFlags & 0x400) != 0 ? 4 : 0) + ((runFlags & 0x800) != 0 ? 4 : 0);
                    if (samples > 10_000_000 || (ulong)pos + (ulong)samples * (uint)stride > (ulong)run.Length)
                        throw new InvalidDataException("Invalid sample table");
                    if ((runFlags & 0x100) == 0) end = checked(end + (ulong)samples * defaultDuration);
                    else for (uint i = 0; i < samples; i++, pos += stride) end = checked(end + U32(run, pos));
                }
                duration = Math.Max(duration, end);
            }
        }
        if (duration == 0 || duration == ulong.MaxValue) throw new InvalidDataException("MP4 has no measurable video duration");
        return new(checked((long)((decimal)duration * 1_000_000 / video.Timescale)), size, fragmented);
    }

    private static Track ReadTrack(byte[] data)
    {
        uint id = 0, timescale = 0;
        ulong duration = 0;
        bool video = false;
        foreach (var box in Boxes(data))
        {
            var body = data.AsSpan(box.Start, box.Length);
            if (box.Type == "tkhd") id = U32(body, body[0] == 1 ? 20 : 12);
            if (box.Type != "mdia") continue;
            foreach (var child in Boxes(body.ToArray()))
            {
                var part = body.Slice(child.Start, child.Length);
                if (child.Type == "mdhd")
                {
                    bool v1 = part[0] == 1;
                    timescale = U32(part, v1 ? 20 : 12);
                    duration = v1 ? U64(part, 24) : U32(part, 16);
                    if (duration is uint.MaxValue or ulong.MaxValue) duration = 0;
                }
                if (child.Type == "hdlr") video = part.Slice(8, 4).SequenceEqual("vide"u8);
            }
        }
        return new(id, timescale, duration, video);
    }

    private static IEnumerable<Box> Boxes(byte[] data)
    {
        for (int offset = 0; offset < data.Length;)
        {
            if (data.Length - offset < 8) throw new InvalidDataException("Truncated metadata box");
            uint size = U32(data, offset);
            string type = Encoding.ASCII.GetString(data, offset + 4, 4);
            int header = 8;
            ulong length = size == 0 ? (ulong)(data.Length - offset) : size;
            if (size == 1) { length = U64(data, offset + 8); header = 16; }
            if (length < (uint)header || length > (ulong)(data.Length - offset)) throw new InvalidDataException("Invalid metadata box length");
            yield return new(type, offset + header, (int)length - header);
            offset += (int)length;
        }
    }
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
    private static ulong U64(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt64BigEndian(data.Slice(offset, 8));
}
