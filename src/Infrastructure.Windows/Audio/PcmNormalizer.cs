using System.Buffers.Binary;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Windows.Audio;

/// <summary>Streaming linear resampler. Phase uses integer sample positions, independent of callback boundaries.</summary>
public sealed class PcmNormalizer
{
    private readonly int rate, channels, blockFrames;
    private byte[] block;
    private int used;
    private long inputFrames, segmentOutput, emitted, segmentStart;
    private double previous;
    public event Action<LiveAudioBlock>? BlockReady;
    public PcmNormalizer(int sampleRate, int channels, int blockMilliseconds = 200)
    {
        if (sampleRate is < 8000 or > 384000 || channels is < 1 or > 32 || blockMilliseconds is < 100 or > 500)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), "Định dạng âm thanh không hợp lệ.");
        rate = sampleRate; this.channels = channels; blockFrames = blockMilliseconds * 16;
        block = new byte[blockFrames * 2];
    }
    public long OutputSamples => emitted + used / 2;
    /// <summary>Anchor a new segment after missing loopback input. The 50 ms tolerance absorbs callback jitter;
    /// comparing against cumulative output also catches repeated short silences instead of letting them accumulate drift.</summary>
    public void SynchronizeSegment(long elapsedUs, int incomingFrames)
    {
        if (elapsedUs < 0 || incomingFrames < 0) throw new ArgumentOutOfRangeException(nameof(elapsedUs));
        long startSample = elapsedUs / 1_000_000 * 16000 + elapsedUs % 1_000_000 * 16000 / 1_000_000 - (long)incomingFrames * 16000 / rate;
        if (startSample - OutputSamples > 800) BeginSegment(startSample);
    }
    /// <summary>A loopback callback after silence starts a new segment at a monotonic sample position.
    /// The timestamp gap explicitly represents missing silent input; no wall-clock timestamps are attached to individual blocks.</summary>
    public void BeginSegment(long samplePosition)
    {
        Flush();
        segmentStart = emitted = Math.Max(emitted, samplePosition);
        inputFrames = segmentOutput = 0;
    }
    public void Append(ReadOnlySpan<float> interleaved)
    {
        if (interleaved.Length % channels != 0) throw new ArgumentException("Thiếu sample của frame âm thanh.");
        for (int offset = 0; offset < interleaved.Length; offset += channels)
        {
            double total = 0;
            for (int ch = 0; ch < channels; ch++) total += float.IsFinite(interleaved[offset + ch]) ? interleaved[offset + ch] : 0;
            double current = total / channels;
            while (segmentOutput * rate <= inputFrames * 16000)
            {
                double fraction = (segmentOutput * rate - (inputFrames - 1) * 16000) / 16000d;
                Put(inputFrames == 0 ? current : previous + (current - previous) * fraction);
                segmentOutput++;
            }
            previous = current; inputFrames++;
        }
    }
    public void AppendPcm(ReadOnlySpan<byte> bytes, int bits, bool floatingPoint)
    {
        int width = bits / 8;
        if (bits is not (16 or 24 or 32) || floatingPoint && bits != 32 || bytes.Length % (width * channels) != 0)
            throw new ArgumentException("Định dạng PCM không được hỗ trợ.");
        // Bounded scratch storage; no allocation proportional to a long session.
        Span<float> frame = stackalloc float[channels];
        for (int offset = 0; offset < bytes.Length; offset += width * channels)
        {
            for (int ch = 0; ch < channels; ch++)
            {
                var sample = bytes.Slice(offset + ch * width, width);
                frame[ch] = floatingPoint ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(sample)) : bits switch
                {
                    16 => BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f,
                    24 => ((sample[0] | sample[1] << 8 | sample[2] << 16) << 8 >> 8) / 8388608f,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(sample) / 2147483648f
                };
            }
            Append(frame);
        }
    }
    public void Flush()
    {
        if (used == 0) return;
        // Final capture block is padded to the minimum supported 100 ms.
        int bytes = Math.Max(3200, used);
        var ready = new LiveAudioBlock(emitted * 1_000_000 / 16000, block.AsMemory(0, bytes));
        emitted += bytes / 2; used = 0; block = new byte[blockFrames * 2];
        BlockReady?.Invoke(ready);
    }
    private void Put(double sample)
    {
        short pcm = (short)Math.Clamp(Math.Round(sample * 32768), short.MinValue, short.MaxValue);
        BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(used), pcm); used += 2;
        if (used != block.Length) return;
        var ready = new LiveAudioBlock((segmentStart + segmentOutput + 1 - blockFrames) * 1_000_000 / 16000, block);
        emitted += blockFrames; used = 0; block = new byte[blockFrames * 2];
        BlockReady?.Invoke(ready);
    }
}
