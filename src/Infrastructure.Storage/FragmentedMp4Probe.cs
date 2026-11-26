using System.Buffers.Binary;
using NeveMedia.Application;

namespace NeveMedia.Infrastructure.Storage;

/// <summary>Conservative ISO BMFF structure probe, not a decoder. A recoverable candidate still needs
/// media verification/finalization before Ready. An incomplete trailing fragment is never advertised as Ready.</summary>
public sealed class FragmentedMp4Probe : IRecoveryProbe
{
    private const int MaxMetadataBytes = 16 * 1024 * 1024;
    public Task<FragmentValidity> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hasFtyp = false; var hasMoov = false; var pendingMoof = false; var fragments = 0;
        while (stream.Position < stream.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReadBox(stream, out var type, out var payloadBytes, out var end)) break;
            switch (type)
            {
                case "ftyp": hasFtyp = payloadBytes >= 8; break;
                case "moov":
                case "moof":
                    if (payloadBytes > MaxMetadataBytes) return Task.FromResult(FragmentValidity.Unknown);
                    var payload = new byte[(int)payloadBytes];
                    stream.ReadExactly(payload);
                    if (type == "moov") hasMoov = HasChildren(payload, "trak", "mvex");
                    else pendingMoof = HasValidTraf(payload);
                    break;
                case "mdat":
                    if (pendingMoof && payloadBytes > 0 && hasFtyp && hasMoov) fragments++;
                    pendingMoof = false;
                    break;
            }
            stream.Position = end;
        }
        // A recognizable MP4 without a complete fMP4 fragment might be an ordinary MP4 or need
        // a stronger media probe. Lack of this specific structure is not proof that it is disposable.
        return Task.FromResult(fragments > 0 ? FragmentValidity.Valid : hasFtyp ? FragmentValidity.Unknown : FragmentValidity.Invalid);
    }

    private static bool HasValidTraf(byte[] moof)
    {
        using var stream = new MemoryStream(moof, writable: false);
        while (stream.Position < stream.Length)
        {
            if (!ReadBox(stream, out var type, out var length, out var end)) return false;
            if (type == "traf")
            {
                var payload = new byte[(int)length]; stream.ReadExactly(payload);
                if (HasChildren(payload, "tfhd", "trun")) return true;
            }
            stream.Position = end;
        }
        return false;
    }

    private static bool HasChildren(byte[] bytes, params string[] required)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var found = new HashSet<string>(StringComparer.Ordinal);
        while (stream.Position < stream.Length)
        {
            if (!ReadBox(stream, out var type, out _, out var end)) return false;
            found.Add(type); stream.Position = end;
        }
        return required.All(found.Contains);
    }

    private static bool ReadBox(Stream stream, out string type, out long payloadBytes, out long end)
    {
        type = ""; payloadBytes = 0; end = stream.Position;
        var start = stream.Position;
        if (stream.Length - start < 8) return false;
        Span<byte> header = stackalloc byte[8]; stream.ReadExactly(header);
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
        type = System.Text.Encoding.ASCII.GetString(header[4..8]);
        var headerBytes = 8;
        if (size == 1)
        {
            if (stream.Length - stream.Position < 8) return false;
            stream.ReadExactly(header); size = BinaryPrimitives.ReadUInt64BigEndian(header); headerBytes = 16;
        }
        if (size == 0) size = (ulong)(stream.Length - start);
        if (size < (ulong)headerBytes || size > (ulong)(stream.Length - start)) return false;
        payloadBytes = (long)size - headerBytes; end = start + (long)size;
        return true;
    }
}
