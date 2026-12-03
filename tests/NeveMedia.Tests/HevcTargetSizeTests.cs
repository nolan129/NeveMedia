using NeveMedia.Application.Media;

namespace NeveMedia.Tests;

public class HevcTargetSizeTests
{
    [Theory]
    [InlineData("hevc_nvenc", 1_000_000L, "p1")]
    [InlineData("hevc_nvenc", null, "p4")]
    [InlineData("h264_nvenc", 1_000_000L, "p4")]
    [InlineData("h264_nvenc", null, "p4")]
    [InlineData("libx265", 1_000_000L, "medium")]
    public void Only_hevc_nvenc_byte_budget_uses_responsive_preset(string encoder, long? bps, string preset)
    {
        var args = MediaCommandBuilder.Encode("in", "out.partial", MediaPolicyTests.Info(), encoder,
            ContainerChoice.Mp4, QualityPreset.Balanced, videoBps: bps).ToList();
        Assert.Equal(preset, args[args.IndexOf("-preset") + 1]);
    }

    [Theory]
    [InlineData(10_000_000, true, .78)]
    [InlineData(20_000_000, true, .88)]
    [InlineData(10_000_000, false, .72)]
    public async Task Affine_encoder_response_accounts_for_audio_and_mux_overhead(long target, bool audio, double efficiency)
    {
        using var f = new MediaFfmpegFixture();
        f.Info = MediaPolicyTests.Info(audio) with { DurationUs = 90_000_000 };
        decimal fixedBytes = audio ? 750_000m : 30_000m;
        f.SizeFromVideoBitrate = bps => (long)(fixedBytes + bps * 11.25m * (decimal)efficiency);
        var result = await Compress(f, target);
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet);
        Assert.InRange(result.ActualBytes, target * 95 / 100, target);
        Assert.Equal(2, result.Attempts);
    }

    [Theory]
    [InlineData(.5)] // A weak response needs the observed slope on attempt three.
    [InlineData(1.8)] // An aggressive response overshoots on attempt two, then interpolates.
    public async Task Nonlinear_encoder_response_converges_with_three_attempts(double exponent)
    {
        using var f = new MediaFfmpegFixture(); f.Info = f.Info with { DurationUs = 90_000_000 };
        const long target = 10_000_000;
        long initial = MediaEncodingPolicy.Budget(target, f.Info.DurationUs, 64_000, 1920, 1080, 30).VideoBps;
        f.SizeFromVideoBitrate = bps => (long)(750_000 + 8_050_000 * Math.Pow((double)bps / initial, exponent));
        var result = await Compress(f, target);
        Assert.True(result.Succeeded, result.Error); Assert.True(result.TargetMet);
        Assert.InRange(result.ActualBytes, 9_500_000, target); Assert.Equal(3, result.Attempts);
    }

    [Theory]
    [InlineData(884_000, 980_000, 2)]
    [InlineData(950_000, 999_999, 1)]
    [InlineData(1_000_000, 999_999, 1)]
    public async Task Hevc_refines_below_95_percent_and_stops_at_boundary(long first, long second, int attempts)
    {
        using var f = new MediaFfmpegFixture(); f.Sizes(first, second);
        var result = await Compress(f, 1_000_000);
        Assert.True(result.TargetMet); Assert.Equal(attempts, result.Attempts);
        Assert.Equal(attempts == 1 ? first : second, result.ActualBytes);
    }

    [Theory]
    [InlineData(884_000, 1_100_000, 980_000, 980_000, true)]
    [InlineData(884_000, 1_100_000, 1_020_000, 884_000, true)]
    [InlineData(1_100_000, 1_050_000, 1_010_000, 1_010_000, false)]
    [InlineData(800_000, 800_000, 800_000, 800_000, true)]
    [InlineData(800_000, 790_000, 810_000, 810_000, true)]
    public async Task Measured_byte_cap_and_best_candidate_survive_overshoot_flat_or_noisy_response(
        long first, long second, long third, long expected, bool met)
    {
        using var f = new MediaFfmpegFixture(); f.Sizes(first, second, third, 999_999);
        var result = await Compress(f, 1_000_000);
        Assert.True(result.Succeeded, result.Error); Assert.Equal(met, result.TargetMet);
        Assert.Equal(3, result.Attempts); Assert.Equal(expected, result.ActualBytes);
        Assert.Equal(expected, new FileInfo(result.OutputPath!).Length); Assert.Single(f.OutputSizes);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(result.OutputPath!)!, "*.partial"));
    }

    [Fact]
    public async Task Failed_refinement_keeps_completed_under_cap_candidate()
    {
        using var f = new MediaFfmpegFixture(); f.Sizes(884_000, 980_000);
        int attempts = 0;
        f.OnEncode = (_, _) => { if (++attempts == 2) f.FailEncode = true; return Task.CompletedTask; };
        var result = await Compress(f, 1_000_000);
        Assert.True(result.Succeeded); Assert.True(result.TargetMet);
        Assert.Equal(884_000, result.ActualBytes); Assert.Equal(2, result.Attempts);
    }

    [Fact]
    public async Task H264_at_98_percent_keeps_its_original_single_attempt_path()
    {
        using var f = new MediaFfmpegFixture(); f.Sizes(980_000, 999_999);
        var source = await f.Source();
        var result = await f.Service.CompressAsync(MediaPolicyTests.Request(1_000_000) with { SourceArtifactId = source.Id });
        Assert.True(result.TargetMet); Assert.Equal(1, result.Attempts); Assert.Equal(980_000, result.ActualBytes);
        Assert.Single(f.OutputSizes);
    }

    [Fact]
    public void Measured_slope_recovers_fixed_overhead_instead_of_scaling_total_bytes()
    {
        // bytes = videoBps * 10 + 1,000,000 (audio + mux); exact affine prediction at 98%.
        Assert.Equal(880_000, MediaEncodingPolicy.RefineHevcBitrate(new(800_000, 9_000_000), new(700_000, 8_000_000),
            10_000_000, 80_000_000, 64_000, 1280, 720, 30));
    }

    [Fact]
    public void Flat_response_is_bounded_by_bitrate_ceiling()
    {
        Assert.Equal(250_000, MediaEncodingPolicy.RefineHevcBitrate(new(200_000, 700_000), new(100_000, 700_000),
            10_000_000, 90_000_000, 64_000, 160, 90, 30));
        Assert.Equal(300_000, MediaEncodingPolicy.RefineHevcBitrate(new(300_000, 700_000), null,
            10_000_000, 90_000_000, 64_000, 160, 90, 30));
    }

    [Fact]
    public void Tiny_oversize_rate_stays_positive() => Assert.Equal(1,
        MediaEncodingPolicy.RefineHevcBitrate(new(1, 100), null, 1, 1_000_000, 64_000, 1280, 720, 30));

    [Fact]
    public void Overshoot_correction_stays_inside_measured_bitrate_bracket()
    {
        long refined = MediaEncodingPolicy.RefineHevcBitrate(new(1_000_000, 11_000_000), new(700_000, 8_000_000),
            10_000_000, 80_000_000, 64_000, 1280, 720, 30);
        Assert.Equal(880_000, refined); Assert.InRange(refined, 700_001, 999_999);
    }

    [Fact]
    public void Small_overshoot_uses_observed_slope_without_forcing_a_five_percent_cut()
    {
        // Real RTX 2060 trace: a forced 5% cut to 928,840 bps produced only 9,283,020 bytes.
        long refined = MediaEncodingPolicy.RefineHevcBitrate(new(977_727, 10_137_935), new(797_903, 8_130_048),
            10_000_000, 90_056_033, 64_000, 1280, 720, 30);
        Assert.InRange(refined, 947_000, 948_000);
        Assert.True(refined > 977_727 * .95m);
    }

    [Theory]
    [InlineData(0, 100)] [InlineData(100, 0)] [InlineData(-1, 100)] [InlineData(100, -1)]
    public void Invalid_measurements_are_rejected(long bps, long bytes) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaEncodingPolicy.RefineHevcBitrate(new(bps, bytes), null,
            10_000_000, 90_000_000, 64_000, 1280, 720, 30));

    private static async Task<MediaJobResult> Compress(MediaFfmpegFixture f, long target)
    {
        var source = await f.Source();
        return await f.Service.CompressAsync(MediaPolicyTests.Request(target) with
        { SourceArtifactId = source.Id, Codec = VideoCodecChoice.H265 });
    }
}
