using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;

namespace NeveMedia.Tests;

/// <summary>Soft subtitle export limited to a selected range: command shape and cue remapping.</summary>
public class SoftSegmentTests
{
    private static string? Value(IReadOnlyList<string> args, string option)
    { int index = args.ToList().IndexOf(option); return index < 0 ? null : args[index + 1]; }

    private static SubtitleCue Cue(string id, long start, long end, string text = "x") =>
        new(id, start, end, text, null, "vi", 1, SubtitleCueStatus.Final);

    [Fact]
    public void Fast_segment_copies_streams_between_the_probed_start_and_end_and_keeps_every_video_and_audio_map()
    {
        var args = MediaCommandBuilder.SoftSubtitleSegment("source.mp4", "out.partial", MediaPolicyTests.Info(), ContainerChoice.Mkv,
            4_000_000, 9_000_000, exact: false);
        Assert.Equal("4", Value(args, "-ss")); Assert.Equal("9", Value(args, "-to"));
        Assert.Equal("copy", Value(args, "-c")); Assert.Equal("make_zero", Value(args, "-avoid_negative_ts"));
        Assert.Contains("0:V", args); Assert.Contains("0:a?", args);
        Assert.DoesNotContain("0:V:0", args); Assert.DoesNotContain("0:a:0?", args);
        Assert.Equal("out.partial", args[^1]);
    }

    [Fact]
    public void Exact_segment_reencodes_the_range_and_keeps_presentation_time_zero_at_the_chosen_frame()
    {
        var args = MediaCommandBuilder.SoftSubtitleSegment("source.mp4", "out.partial", MediaPolicyTests.Info(), ContainerChoice.Mp4,
            5_000_000, 9_000_000, exact: true);
        Assert.Equal("libx264", Value(args, "-c:v")); Assert.Equal("5", Value(args, "-ss")); Assert.Equal("4", Value(args, "-t"));
        Assert.Equal("disabled", Value(args, "-avoid_negative_ts")); Assert.Equal("out.partial", args[^1]);
    }

    [Theory]
    [InlineData(-1, 5_000_000)]
    [InlineData(5_000_000, 5_000_000)]
    [InlineData(6_000_000, 5_000_000)]
    public void Segment_range_must_be_positive_and_ordered(long start, long end) =>
        Assert.ThrowsAny<ArgumentException>(() => MediaCommandBuilder.SoftSubtitleSegment("s", "o", MediaPolicyTests.Info(),
            ContainerChoice.Mkv, start, end, exact: false));

    [Fact]
    public void Segment_range_must_stay_inside_the_source_duration() =>
        Assert.ThrowsAny<ArgumentException>(() => MediaCommandBuilder.SoftSubtitleSegment("s", "o", MediaPolicyTests.Info(),
            ContainerChoice.Mkv, 0, MediaPolicyTests.Info().DurationUs + 1_000_000, exact: false));

    [Fact]
    public void Muxing_a_segment_keeps_source_timestamps_but_the_whole_video_path_is_unchanged()
    {
        var whole = MediaCommandBuilder.SoftSubtitle("in", "out", "s.srt", ContainerChoice.Mkv);
        Assert.DoesNotContain("-copyts", whole); Assert.DoesNotContain("-avoid_negative_ts", whole);
        var ranged = MediaCommandBuilder.SoftSubtitle("in", "out", "s.srt", ContainerChoice.Mkv, preserveTimestamps: true);
        Assert.Contains("-copyts", ranged); Assert.Equal("disabled", Value(ranged, "-avoid_negative_ts"));
    }

    [Fact]
    public void Cues_are_clipped_to_the_range_and_shifted_to_zero_and_outside_cues_are_dropped()
    {
        var cues = new[]
        {
            Cue("before", 0, 4_000_000), Cue("overlap-start", 4_000_000, 6_000_000), Cue("inside", 6_500_000, 7_500_000),
            Cue("overlap-end", 8_500_000, 12_000_000), Cue("after", 10_000_000, 11_000_000)
        };
        var result = SubtitleMediaPolicy.Prepare(cues, SubtitleTextMode.Source, 15_000_000, 5_000_000, 9_000_000);
        Assert.Equal(["overlap-start", "inside", "overlap-end"], result.Select(c => c.Id).ToArray());
        Assert.Equal((0L, 1_000_000L), (result[0].StartUs, result[0].EndUs));
        Assert.Equal((1_500_000L, 2_500_000L), (result[1].StartUs, result[1].EndUs));
        Assert.Equal((3_500_000L, 4_000_000L), (result[2].StartUs, result[2].EndUs));
    }

    [Fact]
    public void A_cue_touching_the_range_edge_without_overlap_is_dropped()
    {
        var result = SubtitleMediaPolicy.Prepare([Cue("edge", 4_000_000, 5_000_000)], SubtitleTextMode.Source, 15_000_000,
            5_000_000, 9_000_000, allowEmpty: true);
        Assert.Empty(result);
    }

    [Fact]
    public void An_empty_range_is_an_error_unless_the_caller_accepts_a_video_without_subtitles()
    {
        var cues = new[] { Cue("outside", 10_000_000, 11_000_000) };
        Assert.Throws<ArgumentException>(() => SubtitleMediaPolicy.Prepare(cues, SubtitleTextMode.Source, 15_000_000, 5_000_000, 9_000_000));
        Assert.Empty(SubtitleMediaPolicy.Prepare(cues, SubtitleTextMode.Source, 15_000_000, 5_000_000, 9_000_000, allowEmpty: true));
    }

    [Fact]
    public void Soft_request_defaults_to_the_whole_video_without_exact_cutting()
    {
        var request = new SoftSubtitleRequest("id", [Cue("a", 0, 1_000_000)], SubtitleTextMode.Source, ContainerChoice.Mkv);
        Assert.Null(request.StartUs); Assert.Null(request.EndUs); Assert.False(request.Exact);
    }
}
