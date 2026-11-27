using NeveMedia.Application.Ai;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Ai;
using Cue = NeveMedia.Application.Ai.SubtitleCue;

namespace NeveMedia.Tests;

public class AiTimelineTests
{
    private static Cue C(string id = "a", long start = 0, long end = 1_000_000, string text = "hello") => AiServiceFixture.Cue(id, start, end, text);
    [Theory]
    [InlineData(-1, -1, 0, 1)] [InlineData(-100, 10, 0, 10)] [InlineData(50, 10, 50, 51)]
    [InlineData(0, 0, 0, 1)] [InlineData(100, 101, 100, 101)] [InlineData(long.MaxValue, long.MaxValue, long.MaxValue - 1, long.MaxValue)]
    public void Clamp_always_produces_valid_interval(long start, long end, long expectedStart, long expectedEnd)
    { var c = SubtitleTimeline.Clamp(C(start: start, end: end)); Assert.Equal(expectedStart, c.StartUs); Assert.Equal(expectedEnd, c.EndUs); }
    [Fact] public void Normalize_sorts_trims_and_omits_empty()
    { var cues = SubtitleTimeline.Normalize([C("b", 3, 4, " b "), C(text: "  "), C("c", 1, 2, " c ")]); Assert.Equal(["c", "b"], cues.Select(c => c.SourceText)); }
    [Fact] public void Revision_wins_for_same_id()
    { Assert.Equal("new", Assert.Single(SubtitleTimeline.Normalize([C(), C(text: "new") with { Revision = 2 }])).SourceText); }
    [Fact] public void Edit_wins_over_higher_AI_revision()
    { Assert.True(Assert.Single(SubtitleTimeline.Normalize([C() with { EditedByUser = true }, C() with { Revision = 20 }])).EditedByUser); }
    [Fact] public void Repeated_overlapping_text_is_removed()
    { Assert.Single(SubtitleTimeline.Normalize([C("a", 0, 10), C("b", 5, 15)])); }
    [Fact] public void Repeated_nonoverlapping_text_is_kept()
    { Assert.Equal(2, SubtitleTimeline.Normalize([C("a", 0, 10), C("b", 10, 15)]).Count); }
    [Fact] public void Different_translation_does_not_deduplicate()
    { Assert.Equal(2, SubtitleTimeline.Normalize([C(), C("b") with { TranslatedText = "other" }]).Count); }
    [Theory] [InlineData(10, 10, 20)] [InlineData(-20, 0, 1)] [InlineData(-5, 0, 5)]
    public void Offset_is_in_media_time(long delta, long start, long end)
    { var c = Assert.Single(SubtitleTimeline.Offset([C(end: 10)], delta)); Assert.Equal(start, c.StartUs); Assert.Equal(end, c.EndUs); }
    [Fact] public void Offset_overflow_is_rejected() => Assert.Throws<OverflowException>(() => SubtitleTimeline.Offset([C(start: 100)], long.MaxValue));
    [Fact] public void Split_preserves_explicit_text_and_marks_edits()
    { var list = SubtitleTimeline.Split(C(text: "hello world") with { TranslatedText = "xin chào" }, 500_000, 6, 4); Assert.Equal(2, list.Count); Assert.Equal("hello", list[0].SourceText); Assert.Equal("world", list[1].SourceText); Assert.Equal("xin", list[0].TranslatedText); Assert.All(list, c => Assert.True(c.EditedByUser)); Assert.NotEqual(list[0].Id, list[1].Id); }
    [Theory] [InlineData(0, 1)] [InlineData(1_000_000, 1)] [InlineData(2, 0)] [InlineData(2, 5)]
    public void Invalid_split_is_rejected(long at, int index) => Assert.Throws<ArgumentOutOfRangeException>(() => SubtitleTimeline.Split(C() with { TranslatedText = null }, at, index));
    [Fact] public void Split_never_guesses_translation() => Assert.Throws<ArgumentException>(() => SubtitleTimeline.Split(C(), 10, 1));
    [Fact] public void Split_without_translation_keeps_nulls() => Assert.All(SubtitleTimeline.Split(C(text: "one two") with { TranslatedText = null }, 10, 4), c => Assert.Null(c.TranslatedText));
    [Fact] public void Merge_preserves_words_and_revision()
    { var merged = SubtitleTimeline.Merge([C("b", 2_000_000, 3_000_000, "world"), C()]); Assert.Equal("hello world", merged.SourceText); Assert.Equal(3_000_000, merged.EndUs); Assert.Equal(2, merged.Revision); Assert.True(merged.EditedByUser); }
    [Fact] public void Merge_missing_translation_keeps_pending()
    { var c = SubtitleTimeline.Merge([C(), C("b", 2_000_000, 3_000_000) with { TranslatedText = null }]); Assert.Null(c.TranslatedText); Assert.Equal(SubtitleCueStatus.TranslationPending, c.Status); }
    [Fact] public void Merge_empty_is_rejected() => Assert.Throws<ArgumentException>(() => SubtitleTimeline.Merge([]));
    [Fact] public void Merge_different_languages_is_rejected() => Assert.Throws<ArgumentException>(() => SubtitleTimeline.Merge([C(), C("b") with { SourceLanguage = "zh" }]));
    [Fact] public void Pause_before_cue_is_subtracted()
    { var c = Assert.Single(SubtitleTimeline.RemapPauses([C(start: 30, end: 40)], [new(10, 20)])); Assert.Equal(20, c.StartUs); Assert.Equal(30, c.EndUs); }
    [Fact] public void Cue_inside_pause_is_omitted() => Assert.Empty(SubtitleTimeline.RemapPauses([C(start: 12, end: 18)], [new(10, 20)]));
    [Fact] public void Cue_crossing_pause_is_split_and_clipped()
    { var cues = SubtitleTimeline.RemapPauses([C(end: 30)], [new(10, 20)]); Assert.Equal(2, cues.Count); Assert.Equal((0L, 10L), (cues[0].StartUs, cues[0].EndUs)); Assert.Equal((10L, 20L), (cues[1].StartUs, cues[1].EndUs)); }
    [Fact] public void Overlapping_pauses_count_once()
    { var c = Assert.Single(SubtitleTimeline.RemapPauses([C(start: 40, end: 50)], [new(10, 25), new(20, 30)])); Assert.Equal(20, c.StartUs); }
    [Fact] public void Pause_after_cue_does_not_move_it() => Assert.Equal(0, Assert.Single(SubtitleTimeline.RemapPauses([C(end: 10)], [new(10, 20)])).StartUs);
    [Theory] [InlineData(-1, 2)] [InlineData(1, 1)] [InlineData(3, 2)]
    public void Invalid_pause_is_rejected(long start, long end) => Assert.Throws<ArgumentException>(() => SubtitleTimeline.RemapPauses([C()], [new(start, end)]));
    [Fact] public void Edit_wins_by_id_even_when_times_change()
    { var edit = C() with { EditedByUser = true }; Assert.Equal(edit, Assert.Single(SubtitleTimeline.PreserveEdits([C(start: 9_000_000, end: 10_000_000)], [edit]))); }
    [Fact] public void Edit_wins_by_overlap_even_when_ids_change()
    { var edit = C() with { EditedByUser = true }; Assert.Equal(edit, Assert.Single(SubtitleTimeline.PreserveEdits([C("new")], [edit]))); }
    [Fact] public void Nonoverlapping_generated_cues_survive_edits()
    { Assert.Equal(2, SubtitleTimeline.PreserveEdits([C("new", 2_000_000, 3_000_000)], [C() with { EditedByUser = true }]).Count); }
    [Fact] public void Previous_unedited_text_is_replaced() => Assert.Equal("new", Assert.Single(SubtitleTimeline.PreserveEdits([C(text: "new")], [C()])).SourceText);
}
