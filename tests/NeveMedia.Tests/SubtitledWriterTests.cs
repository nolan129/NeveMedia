using System.Globalization;
using System.Text;
using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;

namespace NeveMedia.Tests;

public class SubtitledWriterTests
{
    internal static SubtitleCue Cue(string source = "Gốc 中文", string? translation = "Bản dịch", long start = 0,
        long end = 2_000_000, string id = "cue") => new(id, start, end, source, translation, "en", 1, SubtitleCueStatus.Final);

    [Fact]
    public void Ass_is_utf8_without_bom_with_output_resolution_style_and_bilingual_order()
    {
        byte[] bytes = SubtitleAssWriter.WriteUtf8([Cue()], SubtitleTextMode.Bilingual, new(PrimaryColor: "12AB34"), 1280, 720, 5_000_000);
        Assert.False(bytes.Take(3).SequenceEqual(new byte[] { 239, 187, 191 }));
        string ass = new UTF8Encoding(false, true).GetString(bytes);
        Assert.Contains("PlayResX: 1280\nPlayResY: 720", ass);
        Assert.Contains("Style: Default,Segoe UI,36,&H0034AB12", ass);
        Assert.Contains(",3,2,0,2,64,64,43,1", ass);
        Assert.EndsWith("Bản dịch\\NGốc 中文\n", ass);
    }

    [Theory]
    [InlineData(SubtitleTextMode.Source, "Gốc 中文")]
    [InlineData(SubtitleTextMode.Translation, "Bản dịch")]
    [InlineData(SubtitleTextMode.Bilingual, "Bản dịch\\NGốc 中文")]
    public void Text_mode_selects_correct_lines(SubtitleTextMode mode, string expected) =>
        Assert.EndsWith(expected + "\n", SubtitleAssWriter.Write([Cue()], mode, new(), 1920, 1080, 5_000_000));

    [Theory]
    [InlineData(SubtitleTextMode.Translation)] [InlineData(SubtitleTextMode.Bilingual)]
    public void Missing_translation_falls_back_to_source(SubtitleTextMode mode) =>
        Assert.EndsWith("Gốc 中文\n", SubtitleAssWriter.Write([Cue(translation: " ")], mode, new(), 1920, 1080, 5_000_000));

    [Fact]
    public void Escape_blocks_override_tags_literal_backslash_escapes_and_event_injection()
    {
        string ass = SubtitleAssWriter.Write([Cue("{\\pos(1,2)}\\N\\h\r\nDialogue: giả", null)],
            SubtitleTextMode.Source, new(), 3840, 2160, 5_000_000);
        Assert.EndsWith("\\{\\\u2060pos(1,2)\\}\\\u2060N\\\u2060h\\NDialogue: giả\n", ass);
        Assert.Single(ass.Split('\n'), l => l.StartsWith("Dialogue:"));
        Assert.DoesNotContain("{\\pos", ass, StringComparison.Ordinal);
    }

    [Fact]
    public void Sorts_and_formats_hours_and_keeps_sub_centisecond_cue_nonzero()
    {
        var cues = new[] { Cue(start: 3_723_450_000, end: 3_723_450_001, id: "late"), Cue(start: 10_000, end: 20_000) };
        string ass = SubtitleAssWriter.Write(cues, SubtitleTextMode.Source, new(), 1920, 1080, 4_000_000_000);
        string[] lines = ass.Split('\n').Where(l => l.StartsWith("Dialogue:")).ToArray();
        Assert.StartsWith("Dialogue: 0,0:00:00.01,0:00:00.02", lines[0]);
        Assert.StartsWith("Dialogue: 0,1:02:03.45,1:02:03.46", lines[1]);
    }

    [Fact]
    public void Clips_source_times_offsets_to_trim_and_omits_gaps_empty_and_outside_cues()
    {
        SubtitleCue[] cues = [Cue(start: -1_000_000, end: 3_000_000, id: "a"), Cue(start: 4_000_000, end: 9_000_000, id: "b"),
            Cue(start: 0, end: 2_000_000, id: "outside"), Cue(id: "gap") with { Status = SubtitleCueStatus.Gap }, Cue(" ", id: "empty")];
        string ass = SubtitleAssWriter.Write(cues, SubtitleTextMode.Source, new(), 1920, 1080, 8_000_000, 2_000_000, 5_000_000);
        string[] lines = ass.Split('\n').Where(l => l.StartsWith("Dialogue:")).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Dialogue: 0,0:00:00.00,0:00:01.00", lines[0]);
        Assert.StartsWith("Dialogue: 0,0:00:02.00,0:00:03.00", lines[1]);
    }

    [Fact]
    public void Clipping_extreme_negative_times_does_not_overflow()
    {
        var cues = SubtitleMediaPolicy.Prepare([Cue(start: long.MinValue, end: long.MinValue + 1, id: "bad"), Cue()],
            SubtitleTextMode.Source, long.MaxValue, 1, long.MaxValue);
        Assert.Single(cues); Assert.Equal(0, cues[0].StartUs);
    }

    [Fact]
    public void Long_bilingual_CJK_wraps_to_at_most_two_lines_per_language_without_losing_text()
    {
        string source = new('中', 100), translation = string.Concat(Enumerable.Repeat("Việt", 80));
        string ass = SubtitleAssWriter.Write([Cue(source, translation)], SubtitleTextMode.Bilingual, new(), 640, 360, 5_000_000);
        string value = ass.Split('\n').Single(l => l.StartsWith("Dialogue:")).Split(",,", StringSplitOptions.None)[^1];
        Assert.Equal(4, value.Split(@"\N").Length);
        Assert.Equal(translation + source, value.Replace(@"\N", ""));
    }

    [Theory]
    [InlineData("Bad,Font")] [InlineData("x:evil")] [InlineData("x\\evil")] [InlineData("x\nEvent")]
    public void Unsafe_fonts_rejected(string font) => Assert.Throws<ArgumentException>(() => SubtitleMediaPolicy.ValidateStyle(new(FontName: font)));

    [Theory]
    [InlineData(0, 6, "FFFFFF")] [InlineData(16, 6, "FFFFFF")] [InlineData(5, -1, "FFFFFF")]
    [InlineData(5, 31, "FFFFFF")] [InlineData(5, 6, "#FFFFF")] [InlineData(5, 6, "FFFFFG")]
    public void Invalid_style_rejected(int size, int margin, string color) => Assert.Throws<ArgumentException>(() =>
        SubtitleMediaPolicy.ValidateStyle(new(FontSizePercentOfHeight: size, PrimaryColor: color, MarginBottomPercent: margin)));

    [Fact]
    public void Outline_style_and_invariant_numbers_are_independent_of_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
            string ass = SubtitleAssWriter.Write([Cue()], SubtitleTextMode.Source, new(OutlineBox: false), 1920, 1080, 5_000_000);
            Assert.Contains(",1,2,0,2,96,96,65,1", ass); Assert.Contains("0:00:02.00", ass);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
