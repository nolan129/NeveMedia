using NeveMedia.Application.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Verification;

internal static class CueEditorVerification
{
    public static async Task Run(Action<bool, string> check)
    {
        SubtitleCue first = new("first", 1_000_000, 2_000_000, "hello world", null, "en", 1, SubtitleCueStatus.Final);
        var editor = new CueEditorViewModel(new Edits(), "base", [first], 5_000_000);
        editor.Select([first.Id]); editor.SourceSplitIndex = 5;
        check(editor.SplitSelected() && editor.Rows.Count == 2, "cue editor: split at source caret");
        check(editor.Undo() && !editor.HasUnsavedChanges && editor.Redo(), "cue editor: grouped undo and redo");
        check(await editor.SaveAsync() && !editor.HasUnsavedChanges && editor.BaseCuesArtifactId == "new-version", "cue editor: new version save");
        editor.Rows[0].End = "invalid";
        check(editor.HasErrors && !editor.CanSave && !await editor.SaveAsync(), "cue editor: invalid time blocks save");
    }
    private sealed class Edits : ISubtitleEditService
    {
        public Task<SubtitleResult> SaveEditsAsync(string baseCuesArtifactId, IReadOnlyList<SubtitleCue> edited, bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SubtitleResult(true, "new-version", [], edited.Count, null));
    }
}
