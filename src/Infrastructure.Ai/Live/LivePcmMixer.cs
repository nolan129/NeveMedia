using System.Buffers.Binary;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai.Live;

/// <summary>Bounded PCM16 mono 16 kHz mixer. 300 ms grace allows independent input callbacks to arrive.</summary>
public sealed class LivePcmMixer
{
    private const int Frames = 3200;
    private readonly object sync = new();
    private readonly SortedDictionary<long, int[]> pending = [];
    private long emittedUntil;
    public IReadOnlyList<LiveAudioBlock> Append(LiveAudioBlock block, long nowUs)
    {
        if (block.StartUs < 0 || block.Pcm16Mono16k.Length is < 3200 or > 16000 || block.Pcm16Mono16k.Length % 2 != 0)
            throw new ArgumentException("Block âm thanh không hợp lệ.");
        lock (sync)
        {
            long start = block.StartUs / 1_000_000 * 16000 + block.StartUs % 1_000_000 * 16000 / 1_000_000;
            var bytes = block.Pcm16Mono16k.Span;
            for (int i = 0; i < bytes.Length / 2; i++)
            {
                long sample = start + i, index = sample / Frames;
                if (sample < emittedUntil) continue;
                // A source cannot grow storage arbitrarily by supplying future timestamps.
                if (sample > nowUs / 1_000_000 * 16000 + nowUs % 1_000_000 * 16000 / 1_000_000 + 16000)
                    throw new ArgumentException("Timestamp âm thanh nằm ngoài đồng hồ phiên.");
                if (!pending.TryGetValue(index, out var samples)) pending.Add(index, samples = new int[Frames]);
                samples[sample % Frames] += BinaryPrimitives.ReadInt16LittleEndian(bytes.Slice(i * 2, 2));
            }
            return Drain(Math.Max(0, nowUs - 300_000) * 16000 / 1_000_000, false);
        }
    }
    public IReadOnlyList<LiveAudioBlock> Flush() { lock (sync) return Drain(long.MaxValue, true); }
    private IReadOnlyList<LiveAudioBlock> Drain(long limit, bool flush)
    {
        var result = new List<LiveAudioBlock>();
        while (pending.Count > 0)
        {
            var (index, samples) = pending.First();
            if (!flush && (index + 1) * Frames > limit && pending.Count <= 12) break;
            pending.Remove(index);
            byte[] pcm = new byte[Frames * 2];
            for (int i = 0; i < Frames; i++) BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)Math.Clamp(samples[i], short.MinValue, short.MaxValue));
            result.Add(new(index * 200_000, pcm)); emittedUntil = (index + 1) * Frames;
        }
        return result;
    }
}
