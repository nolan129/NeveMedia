using NeveMedia.Application.Media;
using NeveMedia.Domain;

namespace NeveMedia.Tests;

public class MediaPolicyTests
{
    internal static MediaProbeInfo Info(bool audio = true) => new(300_000_000, 1920, 1080, 30, 0, 3_000_000,
        64_000, "h264", "yuv420p", "mov,mp4,m4a,3gp,3g2,mj2", audio
            ? [new("video", "h264", 1920, 1080), new("audio", "aac")] : [new("video", "h264", 1920, 1080)]);
    internal static CompressRequest Request(long bytes = 20_000_000) => new(Guid.NewGuid().ToString(), CompressMode.TargetSize,
        bytes, QualityPreset.Balanced, VideoCodecChoice.H264, ContainerChoice.Mp4);

    [Theory]
    [InlineData(20_000_000, 300_000_000, 64_000, 19_400_000, 453_333)]
    [InlineData(10_000_000, 60_000_000, 64_000, 9_700_000, 1_229_333)]
    [InlineData(50_000_000, 300_000_000, 96_000, 48_500_000, 1_197_333)]
    [InlineData(1_000_000, 10_000_000, 0, 970_000, 776_000)]
    [InlineData(101, 1_000_000, 0, 97, 776)]
    public void Budget_uses_exact_floor_and_integer_bytes(long target, long duration, long audio, long effective, long video)
    {
        var result = MediaEncodingPolicy.Budget(target, duration, audio, 1920, 1080, 30);
        Assert.Equal(effective, result.EffectiveTargetBytes); Assert.Equal(video, result.VideoBps);
    }

    [Fact]
    public void Long_byte_budget_does_not_overflow_intermediates()
    { Assert.Equal((long)decimal.Floor(long.MaxValue * .97m), MediaEncodingPolicy.Budget(long.MaxValue, long.MaxValue, 0, 1920, 1080, 30).EffectiveTargetBytes); }

    [Theory]
    [InlineData(0, 1)] [InlineData(-1, 1)] [InlineData(1, 0)] [InlineData(1, -1)]
    public void Invalid_budget_is_rejected(long target, long duration) => Assert.Throws<ArgumentOutOfRangeException>(() =>
        MediaEncodingPolicy.Budget(target, duration, 0, 1920, 1080, 30));

    [Theory]
    [InlineData(1_000_000, true)] [InlineData(20_000_000, false)]
    public void Floor_warns_in_Vietnamese(long target, bool below)
    {
        var result = MediaEncodingPolicy.Budget(target, 300_000_000, 64_000, 1920, 1080, 30);
        Assert.Equal(below, result.BelowQualityFloor);
        if (below) Assert.Contains("giảm độ phân giải/FPS hoặc cắt ngắn", result.Warning);
    }

    [Fact]
    public void Higher_frame_rate_raises_quality_floor()
    {
        Assert.False(MediaEncodingPolicy.Budget(15_000_000, 300_000_000, 64_000, 1920, 1080, 30).BelowQualityFloor);
        Assert.True(MediaEncodingPolicy.Budget(15_000_000, 300_000_000, 64_000, 1920, 1080, 60).BelowQualityFloor);
    }

    [Theory]
    [InlineData(64_000, 64_000)] [InlineData(96_000, 96_000)] [InlineData(128_000, 64_000)] [InlineData(0, 64_000)]
    public void Audio_budget_uses_source_96k_or_64k(long source, long expected) =>
        Assert.Equal(expected, MediaEncodingPolicy.AudioBps(Info() with { AudioBitrate = source }));
    [Fact] public void Silent_source_has_no_audio_budget() => Assert.Equal(0, MediaEncodingPolicy.AudioBps(Info(false)));

    [Theory]
    [InlineData(720, 1280, 720)] [InlineData(2160, 1920, 1080)] [InlineData(721, 1280, 720)]
    public void Scale_preserves_aspect_even_dimensions_without_upscale(int height, int w, int h) =>
        Assert.Equal((w, h), MediaEncodingPolicy.Dimensions(Info(), height));
    [Fact] public void Portrait_rotation_is_accounted_for() => Assert.Equal((404, 720), MediaEncodingPolicy.Dimensions(Info() with { Rotation = -90 }, 720));
    [Fact] public void Trim_duration_uses_selected_range() => Assert.Equal(2_000_000, MediaEncodingPolicy.Duration(Info(), 1_000_000, 3_000_000));
    [Theory]
    [InlineData(-1, 1)] [InlineData(1, 1)] [InlineData(2, 1)] [InlineData(0, 300_000_001)]
    public void Invalid_trim_range_rejected(long start, long end) => Assert.Throws<ArgumentOutOfRangeException>(() => MediaEncodingPolicy.Duration(Info(), start, end));

    [Fact]
    public void Retry_lowers_bitrate_and_accounts_for_audio()
    {
        var next = MediaEncodingPolicy.RetryBitrate(1_000_000, 1_000_000, 1_200_000, 10_000_000, 64_000);
        Assert.Equal(794_642, next); Assert.InRange(next, 1, 999_999);
    }
    [Fact] public void Tiny_retry_stays_positive() => Assert.Equal(1, MediaEncodingPolicy.RetryBitrate(1, 1, 1000, 1_000_000, 64_000));
    [Fact]
    public void Undershoot_uses_effective_target_ratio_and_two_percent_margin() =>
        Assert.Equal(966_896, MediaEncodingPolicy.UndershootBitrate(712_000, 970_000, 700_000, 1920, 1080, 30));
    [Theory]
    [InlineData(1280, 720, 30, 6_912_000)]
    [InlineData(1920, 1080, 60, 31_104_000)]
    [InlineData(1920, 1080, 0, 15_552_000)]
    [InlineData(3840, 2160, 120, 100_000_000)]
    public void Undershoot_is_capped_by_dimensions_and_frame_rate(int width, int height, double fps, long ceiling) =>
        Assert.Equal(ceiling, MediaEncodingPolicy.UndershootBitrate(100_000, long.MaxValue, 1, width, height, fps));
    [Fact]
    public void Undershoot_never_reduces_an_existing_bitrate_above_refinement_ceiling() =>
        Assert.Equal(10_000_000, MediaEncodingPolicy.UndershootBitrate(10_000_000, 970_000, 700_000, 1280, 720, 30));
    [Fact] public void Quality_values_are_encoder_specific() => Assert.Equal(4, new[] { "libx264", "libx265", "h264_nvenc", "hevc_nvenc" }.Select(e => MediaEncodingPolicy.QualityValue(e, QualityPreset.Balanced)).Distinct().Count());

    [Fact] public void Compatible_small_source_can_be_reused() => Assert.True(MediaEncodingPolicy.CanReuse(Request(), Info(), 1000));
    [Theory]
    [InlineData("codec")] [InlineData("container")] [InlineData("audio")] [InlineData("pixel")] [InlineData("rotation")] [InlineData("hdr")]
    public void Incompatible_source_cannot_be_reused(string change)
    {
        var info = change switch
        {
            "codec" => Info() with { VideoCodec = "hevc" }, "container" => Info() with { Format = "matroska,webm" },
            "audio" => Info() with { Streams = [new("video", "h264"), new("audio", "opus")] },
            "pixel" => Info() with { PixelFormat = "yuv420p10le" }, "rotation" => Info() with { Rotation = 90 }, _ => Info() with { IsHdr = true }
        };
        Assert.False(MediaEncodingPolicy.CanReuse(Request(), info, 1000));
    }
    [Fact] public void Trimming_prevents_reusing_whole_source() => Assert.False(MediaEncodingPolicy.CanReuse(Request() with { StartUs = 1 }, Info(), 1000));

    [Fact]
    public void Encode_arguments_preserve_unicode_spaces_and_metacharacters()
    {
        string input = @"C:\Video tiếng Việt\a & b '測試'.mp4", output = @"C:\Bản tạm\out.partial";
        var args = MediaCommandBuilder.Encode(input, output, Info(), "libx264", ContainerChoice.Mp4, QualityPreset.Balanced, 720, 453_333);
        Assert.Contains(input, args); Assert.Equal(output, args[^1]);
        Assert.Contains("scale=1280:720,setsar=1", args); Assert.Contains("yuv420p", args);
        Assert.Contains("+faststart", args); Assert.Contains("-maxrate", args); Assert.Contains("-bufsize", args);
        Assert.Equal("mp4", args[^2]); Assert.DoesNotContain("-y", args);
    }
    [Theory]
    [InlineData("libx264", "-crf", "23")] [InlineData("libx265", "-crf", "26")]
    [InlineData("h264_nvenc", "-cq", "25")] [InlineData("hevc_nvenc", "-cq", "28")]
    public void Quality_uses_encoder_specific_rate_control(string encoder, string option, string value)
    {
        var args = MediaCommandBuilder.Encode("in", "out", Info(), encoder, ContainerChoice.Mkv, QualityPreset.Balanced).ToList();
        Assert.Equal(value, args[args.IndexOf(option) + 1]); Assert.DoesNotContain("+faststart", args);
        if (encoder.EndsWith("_nvenc")) Assert.Equal("vbr", args[args.IndexOf("-rc") + 1]);
        Assert.DoesNotContain("-multipass", args);
    }
    [Theory]
    [InlineData("h264_nvenc")] [InlineData("hevc_nvenc")]
    public void Nvenc_target_size_uses_cbr_without_vbr_maxrate_or_multipass(string encoder)
    {
        var args = MediaCommandBuilder.Encode("in", "out", Info(), encoder, ContainerChoice.Mp4,
            QualityPreset.Balanced, videoBps: 1_229_333).ToList();
        Assert.Equal("cbr", args[args.IndexOf("-rc") + 1]);
        Assert.Equal("1229333", args[args.IndexOf("-b:v") + 1]);
        Assert.Equal("1229333", args[args.IndexOf("-bufsize") + 1]);
        Assert.DoesNotContain("-maxrate", args); Assert.DoesNotContain("vbr", args);
        Assert.DoesNotContain("-cq", args); Assert.DoesNotContain("-multipass", args);
    }
    [Fact]
    public void Fast_cut_uses_input_seek_and_stream_copy()
    {
        var args = MediaCommandBuilder.FastCut("in", "out", 1_500_000, 3_500_000, ContainerChoice.Mp4).ToList();
        Assert.True(args.IndexOf("-ss") < args.IndexOf("-i")); Assert.Contains("copy", args);
        Assert.Equal("3.5", args[args.IndexOf("-to") + 1]); Assert.DoesNotContain("-vf", args);
    }
    [Fact]
    public void Exact_cut_reencodes_with_selected_duration()
    {
        var args = MediaCommandBuilder.Encode("in", "out", Info(), "libx264", ContainerChoice.Mp4, QualityPreset.High, startUs: 1_500_000, endUs: 3_500_000).ToList();
        Assert.Contains("libx264", args); Assert.DoesNotContain("copy", args); Assert.Equal("2", args[args.IndexOf("-t") + 1]);
    }
    [Fact]
    public void Snapshot_uses_png_and_seek_before_input()
    {
        var args = MediaCommandBuilder.Snapshot("in", "out.partial", 1_234_567).ToList();
        Assert.True(args.IndexOf("-ss") < args.IndexOf("-i")); Assert.Contains("png", args); Assert.Contains("image2", args);
        Assert.Equal("1.234567", args[args.IndexOf("-ss") + 1]);
    }
}
