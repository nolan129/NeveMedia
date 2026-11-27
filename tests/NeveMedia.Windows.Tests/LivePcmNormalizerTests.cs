using System.Buffers.Binary;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Windows.Audio;

namespace NeveMedia.Windows.Tests;

public class LivePcmNormalizerTests
{
    [Theory] [InlineData(48000)] [InlineData(44100)] [InlineData(16000)]
    public void Stereo_downmix_resample_and_block_timestamps_use_output_sample_count(int rate)
    {
        var normalizer = new PcmNormalizer(rate, 2); var blocks = new List<LiveAudioBlock>(); normalizer.BlockReady += blocks.Add;
        float[] pcm = Enumerable.Range(0, rate).SelectMany(_ => new[] { .5f, -.25f }).ToArray();
        normalizer.Append(pcm); normalizer.Flush();
        Assert.Equal(5, blocks.Count);
        for (int i = 0; i < blocks.Count; i++)
        {
            Assert.Equal(i * 200_000L, blocks[i].StartUs); Assert.Equal(6400, blocks[i].Pcm16Mono16k.Length);
            foreach (short sample in Samples(blocks[i])) Assert.Equal(4096, sample);
        }
    }
    [Fact] public void Fractional_resampling_is_independent_of_callback_boundaries()
    {
        float[] pcm = Enumerable.Range(0, 44100 * 2).Select(i => (float)Math.Sin(i * .037)).ToArray();
        var one = Convert(pcm, pcm.Length); var split = Convert(pcm, 74);
        Assert.Equal(one.Select(b => b.StartUs), split.Select(b => b.StartUs));
        Assert.Equal(one.SelectMany(b => b.Pcm16Mono16k.ToArray()), split.SelectMany(b => b.Pcm16Mono16k.ToArray()));
        static List<LiveAudioBlock> Convert(float[] data, int chunk)
        {
            var blocks = new List<LiveAudioBlock>(); var n = new PcmNormalizer(44100, 2); n.BlockReady += blocks.Add;
            for (int offset = 0; offset < data.Length; offset += chunk) n.Append(data.AsSpan(offset, Math.Min(chunk, data.Length - offset)));
            n.Flush(); return blocks;
        }
    }
    [Fact] public void Float_conversion_clips_and_sanitizes_nonfinite_samples()
    {
        var n = new PcmNormalizer(16000, 1); var result = new List<LiveAudioBlock>(); n.BlockReady += result.Add;
        float[] pcm = new float[3200]; float[] values = [-2, -1, -.5f, 0, .5f, 1, 2, float.NaN, float.PositiveInfinity, float.MaxValue]; values.CopyTo(pcm, 0);
        byte[] bytes = new byte[pcm.Length * 4];
        for (int i = 0; i < pcm.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), BitConverter.SingleToInt32Bits(pcm[i]));
        n.AppendPcm(bytes, 32, true);
        Assert.Equal(new short[] { -32768, -32768, -16384, 0, 16384, 32767, 32767, 0, 0, 32767 }, Samples(Assert.Single(result)).Take(values.Length));
    }
    [Theory] [InlineData(16)] [InlineData(24)] [InlineData(32)]
    public void Integer_pcm_little_endian_formats_decode_correctly(int bits)
    {
        var n = new PcmNormalizer(16000, 1); var result = new List<LiveAudioBlock>(); n.BlockReady += result.Add;
        int width = bits / 8; byte[] data = new byte[3200 * width];
        for (int i = 0; i < 3200; i++) data[i * width + width - 1] = 0xc0; // -0.5 full scale in every signed PCM format.
        n.AppendPcm(data, bits, false); Assert.All(Samples(Assert.Single(result)), s => Assert.Equal(-16384, s));
    }
    [Theory] [InlineData(100)] [InlineData(200)] [InlineData(500)]
    public void Block_duration_and_long_session_clock_do_not_drift(int milliseconds)
    {
        var n = new PcmNormalizer(44100, 1, milliseconds); long frames = 0; int blocks = 0;
        n.BlockReady += b => { Assert.Equal(frames * 1_000_000 / 16000, b.StartUs); frames += b.Pcm16Mono16k.Length / 2; blocks++; };
        float[] chunk = new float[4410]; for (int i = 0; i < 600; i++) n.Append(chunk);
        Assert.Equal(60 * 16000, frames); Assert.Equal(60000 / milliseconds, blocks);
    }
    [Fact] public void Upsampling_uses_interpolation_instead_of_repeating_input_frames()
    {
        var n = new PcmNormalizer(8000, 1); var blocks = new List<LiveAudioBlock>(); n.BlockReady += blocks.Add;
        n.Append([0, 1, 0]); n.Flush();
        Assert.Equal(new short[] { 0, 16384, 32767, 16384, 0 }, Samples(Assert.Single(blocks)).Take(5));
    }
    [Fact] public void Loopback_silence_is_an_explicit_gap_between_sample_based_timestamps()
    {
        var n = new PcmNormalizer(16000, 1); var blocks = new List<LiveAudioBlock>(); n.BlockReady += blocks.Add;
        n.Append(new float[3200]); n.BeginSegment(32000); n.Append(new float[3200]);
        Assert.Equal(new long[] { 0, 2_000_000 }, blocks.Select(b => b.StartUs));
    }
    [Fact] public void Repeated_short_silences_are_detected_from_cumulative_sample_position()
    {
        var n = new PcmNormalizer(16000, 1, 100); var blocks = new List<LiveAudioBlock>(); n.BlockReady += blocks.Add;
        n.SynchronizeSegment(100_000, 1600); n.Append(new float[1600]);
        // 30 ms gaps are individually below the jitter tolerance; together they must not accumulate drift.
        n.SynchronizeSegment(230_000, 1600); n.Append(new float[1600]);
        n.SynchronizeSegment(360_000, 1600); n.Append(new float[1600]);
        Assert.Equal(new long[] { 0, 100_000, 260_000 }, blocks.Select(b => b.StartUs));
        Assert.Equal(5760, n.OutputSamples);
    }
    [Fact] public void Final_short_block_is_padded_to_one_hundred_ms_and_flush_is_idempotent()
    {
        var n = new PcmNormalizer(16000, 1); var blocks = new List<LiveAudioBlock>(); n.BlockReady += blocks.Add;
        n.Append(new float[800]); n.Flush(); n.Flush(); Assert.Equal(3200, Assert.Single(blocks).Pcm16Mono16k.Length);
    }
    [Theory] [InlineData(0, 1, 200)] [InlineData(16000, 0, 200)] [InlineData(16000, 1, 99)] [InlineData(16000, 1, 501)]
    public void Invalid_formats_are_rejected(int rate, int channels, int ms) => Assert.Throws<ArgumentOutOfRangeException>(() => new PcmNormalizer(rate, channels, ms));
    [Fact] public async Task Capture_stop_and_dispose_without_device_are_idempotent()
    {
        var capture = new WasapiLiveAudioCapture(); await capture.StopAsync(); await capture.StopAsync();
        await capture.DisposeAsync(); await capture.DisposeAsync(); await capture.StopAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => capture.StartAsync(LiveAudioSourceKind.SystemLoopback, null));
    }
    private static short[] Samples(LiveAudioBlock b)
    {
        var pcm = b.Pcm16Mono16k.Span; short[] result = new short[pcm.Length / 2];
        for (int i = 0; i < result.Length; i++) result[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]);
        return result;
    }
}
