using System.Globalization;
using System.Text;
using NeveMedia.Application.Ai;

namespace NeveMedia.Tests;

public class AiExporterTests
{
    [Theory] [InlineData("srt", "00:00:01,234 --> 00:00:02,345")] [InlineData("vtt", "00:00:01.234 --> 00:00:02.345")]
    public void Media_timestamps_use_correct_separator(string format, string expected)
    { Assert.Contains(expected, SubtitleExporter.Export([AiServiceFixture.Cue(start: 1_234_567, end: 2_345_678)], format)); }
    [Theory] [InlineData("srt")] [InlineData("vtt")] [InlineData("txt")]
    public void Utf8_preserves_Chinese_Vietnamese_names_numbers_and_two_lines(string format)
    { string value = Encoding.UTF8.GetString(SubtitleExporter.ExportUtf8([AiServiceFixture.Cue(text: "张伟 Neve 2026", translation: "Trương Vĩ Neve 2026")], format)); Assert.Contains("张伟 Neve 2026\nTrương Vĩ Neve 2026\n", value); Assert.DoesNotContain('\uFEFF', value); }
    [Fact] public void Vtt_has_header_and_escapes_markup() => Assert.Equal("WEBVTT\n\n00:00:00.000 --> 00:00:01.000\n&lt;b&gt;&amp;\n\n", SubtitleExporter.Export([AiServiceFixture.Cue(text: "<b>&", translation: null)], "vtt"));
    [Fact] public void Txt_has_no_timestamps_or_header() => Assert.Equal("Neve 2026\n", SubtitleExporter.Export([AiServiceFixture.Cue()], "txt", true, false));
    [Theory] [InlineData("srt", "00:00:00,000 --> 00:00:00,001")] [InlineData("vtt", "00:00:00.000 --> 00:00:00.001")]
    public void Submillisecond_cues_do_not_collapse(string format, string expected) => Assert.Contains(expected, SubtitleExporter.Export([AiServiceFixture.Cue(end: 1)], format));
    [Fact] public void Hours_can_exceed_twenty_four() => Assert.Contains("25:00:00,000", SubtitleExporter.Export([AiServiceFixture.Cue(start: 90_000_000_000, end: 90_001_000_000)], "srt"));
    [Fact] public void Export_is_independent_of_current_culture()
    { var old = CultureInfo.CurrentCulture; try { CultureInfo.CurrentCulture = new("vi-VN"); Assert.Contains("00:00:00.000", SubtitleExporter.Export([AiServiceFixture.Cue()], "vtt")); } finally { CultureInfo.CurrentCulture = old; } }
    [Fact] public void Translation_only_does_not_invent_missing_translation() => Assert.Empty(SubtitleExporter.Export([AiServiceFixture.Cue(translation: null)], "srt", false, true));
    [Fact] public void Source_only_does_not_include_translation() => Assert.DoesNotContain("tiếng Việt", SubtitleExporter.Export([AiServiceFixture.Cue()], "srt", true, false));
    [Fact] public void Empty_input_is_valid_vtt() => Assert.Equal("WEBVTT\n\n", SubtitleExporter.Export([], "vtt"));
    [Fact] public void Unknown_format_is_rejected() => Assert.Throws<ArgumentException>(() => SubtitleExporter.Export([], "ass"));
    [Fact] public void Newlines_cannot_inject_extra_cues() => Assert.DoesNotContain("\n\n999", SubtitleExporter.Export([AiServiceFixture.Cue(text: "a\n\n999\r\0")], "srt"));
}
