using System.Diagnostics;
using NeveMedia.Application.Media;

namespace NeveMedia.Tests;

public class SubtitledCommandTests
{
    [Theory]
    [InlineData(ContainerChoice.Mkv, "srt", "matroska")]
    [InlineData(ContainerChoice.Mp4, "mov_text", "mp4")]
    public void Soft_maps_all_original_video_audio_and_new_default_subtitle_without_encoding(ContainerChoice container, string codec, string muxer)
    {
        var args = MediaCommandBuilder.SoftSubtitle(@"C:\Nguồn & 測試\video.mp4", "out.partial", "subtitles.srt", container);
        Assert.Equal("copy", Value(args, "-c:v")); Assert.Equal("copy", Value(args, "-c:a"));
        Assert.Equal(codec, Value(args, "-c:s")); Assert.Equal(muxer, Value(args, "-f"));
        Assert.Contains("0:V", args); Assert.Contains("0:a?", args); Assert.Contains("1:s:0", args);
        Assert.Contains("language=vie", args); Assert.Contains("title=Phụ đề", args); Assert.Equal("default", Value(args, "-disposition:s:0"));
        Assert.DoesNotContain("-vf", args); Assert.Equal("out.partial", args[^1]); Assert.Contains("-n", args);
    }

    [Theory]
    [InlineData("h264_nvenc", 720, "-cq", "25")]
    [InlineData("libx264", null, "-crf", "23")]
    [InlineData("hevc_nvenc", 720, "-cq", "28")]
    [InlineData("libx265", null, "-crf", "26")]
    public void Burn_renders_after_scale_and_uses_requested_quality_encoder_trim_and_audio_copy(string encoder, int? height, string qualityOption, string quality)
    {
        var args = MediaCommandBuilder.BurnIn("source", "out.partial", MediaPolicyTests.Info(), encoder, ContainerChoice.Mp4,
            QualityPreset.Balanced, "subtitles.ass", @"C:\Windows\Fonts", height, 1_000_000, 3_000_000);
        Assert.StartsWith(height is null ? "scale=1920:1080,setsar=1,subtitles=filename=subtitles.ass:" : "scale=1280:720,setsar=1,subtitles=filename=subtitles.ass:", Value(args, "-vf"));
        Assert.Equal(encoder, Value(args, "-c:v")); Assert.Equal(quality, Value(args, qualityOption));
        Assert.Equal("copy", Value(args, "-c:a")); Assert.DoesNotContain("-b:a", args);
        Assert.Equal("1", Value(args, "-ss")); Assert.Equal("2", Value(args, "-t"));
    }

    [Fact]
    public void Non_aac_audio_is_encoded_as_aac_and_silent_input_remains_silent()
    {
        var info = MediaPolicyTests.Info() with { Streams = [new("video", "h264"), new("audio", "opus")] };
        var args = MediaCommandBuilder.BurnIn("s", "o", info, "libx264", ContainerChoice.Mkv, QualityPreset.Small, "s.ass", "Fonts");
        Assert.Equal("aac", Value(args, "-c:a")); Assert.Contains("-b:a", args);
        args = MediaCommandBuilder.BurnIn("s", "o", MediaPolicyTests.Info(false), "libx264", ContainerChoice.Mkv, QualityPreset.High, "s.ass", "Fonts");
        Assert.Contains("-an", args); Assert.DoesNotContain("-c:a", args);
    }

    [Theory]
    [InlineData(@"C:\Windows\Fonts")]
    [InlineData(@"D:\Thư mục có dấu\a'b [fonts],x;y")]
    public void Fonts_path_round_trips_both_filtergraph_escape_layers(string path)
    {
        string escaped = MediaCommandBuilder.EscapeFilterValue(path);
        Assert.Equal(path, Unescape(Unescape(escaped)));
        Assert.DoesNotContain("\n", escaped);
    }

    [Fact]
    public void Working_directory_and_tokens_reach_ProcessStartInfo_without_a_shell()
    {
        var command = MediaRuntime.New("ProcessCommand", "ffmpeg.exe", new[] { "-vf", "subtitles=filename=subtitles.ass" }, true);
        string path = @"E:\Tạm có dấu\job";
        command.GetType().GetProperty("WorkingDirectory")!.SetValue(command, path);
        var info = MediaRuntime.Static<ProcessStartInfo>("ProcessRunner", "CreateStartInfo", command);
        Assert.Equal(path, info.WorkingDirectory); Assert.False(info.UseShellExecute); Assert.Equal(2, info.ArgumentList.Count);
    }

    [Theory]
    [InlineData("../s.ass")] [InlineData("C:\\s.ass")] [InlineData("x.ass:evil")] [InlineData("x ass.ass")]
    public void Untrusted_ass_paths_rejected(string path) => Assert.Throws<ArgumentException>(() => MediaCommandBuilder.BurnIn(
        "s", "o", MediaPolicyTests.Info(), "libx264", ContainerChoice.Mp4, QualityPreset.Balanced, path, "Fonts"));

    [Theory]
    [InlineData("vie:evil")] [InlineData("vi")] [InlineData("-i")] [InlineData("v\ne")]
    public void Unsafe_language_rejected(string language) => Assert.Throws<ArgumentException>(() =>
        MediaCommandBuilder.SoftSubtitle("s", "o", "srt", ContainerChoice.Mp4, language));

    internal static string? Value(IReadOnlyList<string> args, string key)
    { int index = args.ToList().IndexOf(key); return index < 0 ? null : args[index + 1]; }

    private static string Unescape(string text)
    {
        var result = new System.Text.StringBuilder();
        for (int i = 0; i < text.Length; i++) { if (text[i] == '\\' && i + 1 < text.Length) i++; result.Append(text[i]); }
        return result.ToString();
    }
}
