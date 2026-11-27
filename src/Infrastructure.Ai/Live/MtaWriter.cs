using System.Buffers.Binary;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai.Live;

/// <summary>Single writer, MTA1 v1. Audio stays in memory and in the authenticated pipe.</summary>
public sealed class MtaWriter(Stream output)
{
    private ulong sequence;
    public async Task WriteAsync(LiveAudioBlock block, CancellationToken cancellationToken = default)
    {
        int bytes = block.Pcm16Mono16k.Length;
        if (block.StartUs < 0 || bytes is <= 0 or > 32000 || (bytes & 1) != 0)
            throw new ArgumentException("Block âm thanh PCM16 không hợp lệ.", nameof(block));
        byte[] header = new byte[48];
        "MTA1"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 48);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), sequence++);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 1);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(24), block.StartUs);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), 16000);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(36), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(38), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), (uint)bytes / 2);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), (uint)bytes);
        await output.WriteAsync(header, cancellationToken);
        await output.WriteAsync(block.Pcm16Mono16k, cancellationToken);
        await output.FlushAsync(cancellationToken);
    }
}
