using NeveMedia.Application.Ai;

namespace NeveMedia.Tests;

public class CueEditorApplicationTests
{
    private static SubtitleCue Cue(string id = "a") => new(id, 1000, 2000, "hello", "chào", "en", 1, SubtitleCueStatus.Final);
    [Fact]
    public void Whitespace_normalizes_without_marking_unchanged_cue_and_metadata_cannot_remove_edit_protection()
    {
        var original = Cue() with { EditedByUser = true, Revision = 8 };
        var result = Assert.Single(SubtitleEdits.Prepare([original with { SourceText = "  hello  ", EditedByUser = false, Revision = 1 }], [original]));
        Assert.Equal(original, result);
    }
    [Fact]
    public void Changed_existing_revision_is_based_on_trusted_base_and_new_cue_is_marked_edited()
    {
        var original = Cue();
        var result = SubtitleEdits.Prepare([original with { EndUs = 2500, Revision = 999 }, Cue("new")], [original]);
        Assert.All(result, cue => Assert.True(cue.EditedByUser)); Assert.Equal(2, result.Single(c => c.Id == "a").Revision);
        Assert.Equal(1, result.Single(c => c.Id == "new").Revision);
    }
    [Fact]
    public void Revision_overflow_is_rejected_and_long_cue_is_allowed_for_editor_warning()
    {
        var original = Cue() with { Revision = int.MaxValue };
        Assert.Throws<OverflowException>(() => SubtitleEdits.Prepare([original with { SourceText = "new" }], [original]));
        var longCue = Cue() with { EndUs = 15_000_000 };
        Assert.Single(SubtitleEdits.Prepare([longCue], []));
    }
    [Fact]
    public void PreserveEdits_keeps_both_split_parts_over_new_AI_intervals()
    {
        var original = Cue() with { StartUs = 0, EndUs = 1_000_000 };
        var parts = SubtitleTimeline.Split(original, 500_000, 2, 2);
        var edited = SubtitleEdits.Prepare(parts, [original]);
        var result = SubtitleTimeline.PreserveEdits([original with { Id = "new-ASR-id", SourceText = "AI replacement" }], edited);
        Assert.Equal(edited, result); Assert.All(result, cue => Assert.True(cue.EditedByUser));
    }
}
