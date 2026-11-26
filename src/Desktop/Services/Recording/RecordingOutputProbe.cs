using System.Buffers.Binary;
using System.IO;
using NeveMedia.Application.Recording;
using NeveMedia.Infrastructure.Media.Recorder;

namespace NeveMedia.Desktop.Services.Recording;

internal sealed class RecordingOutputProbe : IRecordingOutputProbe
{
    public RecordingMediaInfo Read(string path)
    {
        var info = Mp4Probe.Read(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[16];
        while (stream.Position < stream.Length)
        {
            long start = stream.Position;
            stream.ReadExactly(header[..8]);
            long length = BinaryPrimitives.ReadUInt32BigEndian(header);
            int headerSize = 8;
            if (length == 1) { stream.ReadExactly(header[8..]); length = checked((long)BinaryPrimitives.ReadUInt64BigEndian(header[8..])); headerSize = 16; }
            if (length == 0) length = stream.Length - start;
            if (length < headerSize || length > stream.Length - start) throw new InvalidDataException("Invalid MP4 box.");
            if (header[4..8].SequenceEqual("moov"u8))
            {
                if (length - headerSize > 16 * 1024 * 1024) throw new InvalidDataException("MP4 metadata is too large.");
                byte[] metadata = new byte[checked((int)(length - headerSize))];
                stream.ReadExactly(metadata);
                foreach (var track in Children(metadata, "trak"))
                {
                    bool video = Children(track, "mdia").Any(m => Children(m, "hdlr").Any(h => h.Length >= 12 && h.AsSpan(8, 4).SequenceEqual("vide"u8)));
                    if (!video) continue;
                    byte[] tkhd = Children(track, "tkhd").Single();
                    if (tkhd.Length < 8) throw new InvalidDataException("Invalid track dimensions.");
                    int width = checked((int)(BinaryPrimitives.ReadUInt32BigEndian(tkhd.AsSpan(tkhd.Length - 8)) >> 16));
                    int height = checked((int)(BinaryPrimitives.ReadUInt32BigEndian(tkhd.AsSpan(tkhd.Length - 4)) >> 16));
                    return new(info.DurationUs, info.SizeBytes, width, height);
                }
            }
            stream.Position = checked(start + length);
        }
        throw new InvalidDataException("No video dimensions in MP4 metadata.");
    }
    private static IEnumerable<byte[]> Children(byte[] data, string type)
    {
        for (int offset = 0; offset < data.Length;)
        {
            if (data.Length - offset < 8) throw new InvalidDataException("Truncated MP4 metadata.");
            long length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            int headerSize = 8;
            if (length == 1)
            {
                if (data.Length - offset < 16) throw new InvalidDataException("Truncated MP4 metadata.");
                length = checked((long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset + 8))); headerSize = 16;
            }
            if (length == 0) length = data.Length - offset;
            if (length < headerSize || length > data.Length - offset) throw new InvalidDataException("Invalid MP4 metadata.");
            if (System.Text.Encoding.ASCII.GetString(data, offset + 4, 4) == type)
                yield return data.AsSpan(offset + headerSize, checked((int)length - headerSize)).ToArray();
            offset = checked(offset + (int)length);
        }
    }
}
