using System.Collections;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests;

public class CueEditorViewModelTests
{
    private static SubtitleCue Cue(string id = "a", long start = 1_000_000, long end = 3_000_000,
        string text = "hello world", string? translation = null) => new(id, start, end, text, translation, "en", 1, SubtitleCueStatus.Final);
    private static dynamic Create(Edits? service = null, SubtitleCue[]? cues = null, long duration = 60_000_000, int limit = 100)
    {
        var assembly = ((object)SubtitleFixture.Session()).GetType().Assembly;
        return Activator.CreateInstance(assembly.GetType("NeveMedia.Desktop.ViewModels.CueEditorViewModel", true)!,
            service ?? new Edits(), "basis", cues ?? [Cue(), Cue("b", 3_500_000, 5_500_000, "next sentence")], duration, limit)!;
    }
    private static dynamic Row(dynamic vm, int index = 0) => ((IEnumerable)vm.Rows).Cast<object>().ElementAt(index);
    private static int Count(dynamic vm) => ((IEnumerable)vm.Rows).Cast<object>().Count();
    private static void Select(dynamic vm, params string[] ids) => vm.Select(ids);
    private static void Event(object vm, string name, Delegate handler) => vm.GetType().GetEvent(name)!.AddEventHandler(vm, handler);

    public sealed class Edits : ISubtitleEditService
    {
        public int Calls;
        public string? BaseId;
        public IReadOnlyList<SubtitleCue> Saved = [];
        public (bool Srt, bool Vtt, bool Txt) Formats;
        public SubtitleResult Result = new(true, "version-2", [new("srt", "srt-output", "fixture.srt")], 2, null);
        public TaskCompletionSource<SubtitleResult>? Pending;
        public Exception? Error;
        public Task<SubtitleResult> SaveEditsAsync(string baseCuesArtifactId, IReadOnlyList<SubtitleCue> edited, bool exportSrt, bool exportVtt, bool exportTxt, CancellationToken cancellationToken = default)
        {
            Calls++; BaseId = baseCuesArtifactId; Saved = edited.ToArray(); Formats = (exportSrt, exportVtt, exportTxt);
            return Error is { } e ? Task.FromException<SubtitleResult>(e) : Pending?.Task ?? Task.FromResult(Result);
        }
    }

    [Fact]
    public void Cell_edit_is_one_undo_action_and_reverting_returns_to_clean_state()
    {
        dynamic vm = Create(); Assert.False((bool)vm.HasUnsavedChanges);
        vm.BeginEdit(); Row(vm).Source = "h"; Row(vm).Source = "he"; Row(vm).Source = "edited text"; vm.CommitEdit();
        Assert.True((bool)vm.HasUnsavedChanges); Assert.Contains("Đã sửa", (string)Row(vm).State);
        Assert.True((bool)vm.Undo()); Assert.Equal("hello world", (string)Row(vm).Source); Assert.False((bool)vm.HasUnsavedChanges);
        Assert.False((bool)vm.CanUndo); Assert.True((bool)vm.Redo()); Assert.Equal("edited text", (string)Row(vm).Source);
        Assert.True((bool)vm.Undo()); Row(vm).Source = "new branch"; Assert.False((bool)vm.CanRedo);
    }

    [Fact]
    public void Cancel_edit_restores_draft_without_adding_history()
    {
        dynamic vm = Create(); vm.BeginEdit(); Row(vm).Start = "bad"; Row(vm).Source = "typing"; vm.CancelEdit();
        Assert.False((bool)vm.HasErrors); Assert.False((bool)vm.HasUnsavedChanges); Assert.False((bool)vm.CanUndo);
    }

    [Fact]
    public void Merge_requires_adjacent_selection_and_undo_redo_restores_all_rows()
    {
        dynamic vm = Create(cues: [Cue(), Cue("b", 3_500_000, 5_500_000, "next"), Cue("c", 6_000_000, 7_000_000, "last")]);
        Select(vm, "a", "c"); Assert.False((bool)vm.MergeSelected()); Assert.Contains("liên tiếp", (string)vm.Status); Assert.False((bool)vm.HasUnsavedChanges);
        Select(vm, "a", "b"); Assert.True((bool)vm.MergeSelected()); Assert.Equal(2, Count(vm)); Assert.Equal("hello world next", (string)Row(vm).Source);
        Assert.Equal("00:05.500", (string)Row(vm).End); Assert.True((bool)vm.Undo()); Assert.Equal(3, Count(vm));
        Assert.True((bool)vm.Redo()); Assert.Equal(2, Count(vm));
    }

    [Fact]
    public void Mixed_language_merge_is_rejected_without_mutation()
    {
        dynamic vm = Create(cues: [Cue(), Cue("b", 4_000_000, 5_000_000) with { SourceLanguage = "zh" }]);
        Select(vm, "a", "b"); Assert.False((bool)vm.MergeSelected()); Assert.Equal(2, Count(vm)); Assert.False((bool)vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Split_uses_caret_ratio_and_explicit_translation_boundary_and_is_one_action()
    {
        var service = new Edits(); dynamic vm = Create(service, [Cue(translation: "xin chao")]); Select(vm, "a");
        vm.SourceSplitIndex = 5;
        Assert.False((bool)vm.SplitSelected()); Assert.Contains("bản dịch", (string)vm.Status); Assert.Equal(1, Count(vm));
        vm.TranslationSplitIndex = 3; Assert.True((bool)vm.SplitSelected()); Assert.Equal(2, Count(vm));
        Assert.Equal("hello", (string)Row(vm).Source); Assert.Equal("world", (string)Row(vm, 1).Source);
        Assert.Equal("xin", (string)Row(vm).Translation); Assert.Equal("chao", (string)Row(vm, 1).Translation);
        Assert.True((bool)await vm.SaveAsync(CancellationToken.None));
        Assert.Equal(1_000_000 + 2_000_000L * 5 / 11, service.Saved[0].EndUs);
        Assert.Equal(service.Saved[0].EndUs, service.Saved[1].StartUs);
        Assert.True((bool)vm.Undo()); Assert.Equal(1, Count(vm)); Assert.True((bool)vm.HasUnsavedChanges);
        Assert.True((bool)vm.Redo()); Assert.Equal(2, Count(vm)); Assert.False((bool)vm.HasUnsavedChanges);
    }

    [Theory] [InlineData("00:01.750", true)] [InlineData("00:01.000", false)] [InlineData("00:03.000", false)] [InlineData("-00:01.000", false)] [InlineData("bad", false)]
    public void Split_accepts_explicit_time_only_inside_cue(string time, bool succeeds)
    {
        dynamic vm = Create(cues: [Cue()]); Select(vm, "a"); vm.SourceSplitIndex = 5; vm.SplitTime = time;
        Assert.Equal(succeeds, (bool)vm.SplitSelected()); Assert.Equal(succeeds ? 2 : 1, Count(vm));
    }

    [Theory] [InlineData("250", true)] [InlineData("-500", true)] [InlineData("-2000", false)] [InlineData("60000", false)]
    [InlineData("9223372036854775807", false)] [InlineData("NaN", false)]
    public void Offset_is_atomic_and_checks_negative_duration_and_overflow(string milliseconds, bool succeeds)
    {
        dynamic vm = Create(); vm.OffsetMilliseconds = milliseconds;
        Assert.Equal(succeeds, (bool)vm.ApplyOffset());
        if (succeeds)
        { Assert.True((bool)vm.HasUnsavedChanges); Assert.True((bool)vm.Undo()); Assert.Equal("00:01.000", (string)Row(vm).Start); Assert.True((bool)vm.Redo()); }
        else { Assert.Equal("00:01.000", (string)Row(vm).Start); Assert.False((bool)vm.HasUnsavedChanges); }
    }

    [Fact]
    public void Delete_and_bounded_history_work_with_invalid_drafts()
    {
        dynamic vm = Create(limit: 2);
        Row(vm).Source = "edit one"; Row(vm).Source = "edit two"; Row(vm).Source = "edit three";
        Assert.True((bool)vm.Undo()); Assert.True((bool)vm.Undo()); Assert.False((bool)vm.Undo()); Assert.Equal("edit one", (string)Row(vm).Source);
        Row(vm).End = "invalid"; Select(vm, "a"); Assert.True((bool)vm.DeleteSelected()); Assert.Equal(1, Count(vm)); Assert.False((bool)vm.HasErrors);
        Assert.True((bool)vm.Undo()); Assert.True((bool)vm.HasErrors);
    }

    [Theory] [InlineData("Start", "-00:01.000")] [InlineData("Start", "00:60.000")] [InlineData("Start", "00:01.00")]
    [InlineData("End", "00:00.000")] [InlineData("End", "01:00.001")] [InlineData("End", "999999999999999999:00.000")] [InlineData("Source", " ")]
    public async Task Validation_blocks_save_and_undo_restores_valid_state(string property, string value)
    {
        var service = new Edits(); dynamic vm = Create(service); object row = Row(vm);
        row.GetType().GetProperty(property)!.SetValue(row, value);
        Assert.True((bool)vm.HasErrors); Assert.False((bool)vm.CanSave); Assert.False((bool)await vm.SaveAsync(CancellationToken.None)); Assert.Equal(0, service.Calls);
        Assert.True((bool)vm.Undo()); Assert.False((bool)vm.HasErrors); Assert.False((bool)vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Duration_warnings_and_overlap_are_nonblocking_and_statuses_are_visible()
    {
        var service = new Edits(); dynamic vm = Create(service,
            [Cue(end: 1_200_000) with { Status = SubtitleCueStatus.TranslationPending }, Cue("b", 1_100_000, 15_000_000, "long") with { Status = SubtitleCueStatus.Gap }]);
        Assert.False((bool)vm.HasErrors); Assert.True((bool)vm.HasWarnings); Assert.Contains("Ngắn", (string)Row(vm).Warning);
        Assert.Contains("Chồng lấn", (string)Row(vm).Warning); Assert.Contains("Dài", (string)Row(vm, 1).Warning);
        Assert.Contains("Chờ dịch", (string)Row(vm).State); Assert.Contains("Khoảng trống", (string)Row(vm, 1).State);
        Assert.True((bool)await vm.SaveAsync(CancellationToken.None)); Assert.Equal(1, service.Calls);
    }

    [Fact]
    public async Task Seek_and_open_player_emit_source_microseconds_without_mutating_cues()
    {
        dynamic vm = Create(); long sought = -1, opened = -1;
        Event(vm, "SeekRequested", (Action<long>)(position => sought = position));
        Event(vm, "OpenPlayerRequested", (Func<long, Task>)(position => { opened = position; return Task.CompletedTask; }));
        Select(vm, "b"); vm.RequestSeek(); Assert.Equal(3_500_000, sought);
        Select(vm, "a", "b"); vm.RequestSeek("b"); Assert.Equal(3_500_000, sought); Select(vm, "b");
        object command = vm.OpenPlayerCommand; ((System.Windows.Input.ICommand)command).Execute(null);
        await Task.CompletedTask; Assert.Equal(sought, opened); Assert.False((bool)vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Save_rebases_onto_new_version_preserves_flags_and_history_and_reports_success()
    {
        var service = new Edits(); dynamic vm = Create(service); Row(vm).Translation = "xin chào";
        Assert.True((bool)await vm.SaveAsync(CancellationToken.None)); Assert.Equal("basis", service.BaseId); Assert.Equal("version-2", (string)vm.BaseCuesArtifactId);
        Assert.True(service.Saved[0].EditedByUser); Assert.Equal(2, service.Saved[0].Revision); Assert.False(service.Saved[1].EditedByUser); Assert.Equal(1, service.Saved[1].Revision);
        Assert.False((bool)vm.HasUnsavedChanges); Assert.Contains("Đã lưu bản mới", (string)vm.Status);
        Row(vm).Translation = "lần hai"; service.Result = service.Result with { CuesArtifactId = "version-3" };
        Assert.True((bool)await vm.SaveAsync(CancellationToken.None)); Assert.Equal("version-2", service.BaseId); Assert.Equal(3, service.Saved[0].Revision);
        Assert.True((bool)vm.Undo()); Assert.True((bool)vm.HasUnsavedChanges);
    }

    [Theory] [InlineData("failure")] [InlineData("exception")] [InlineData("cancel")] [InlineData("same-id")]
    public async Task Save_failure_keeps_dirty_draft_and_base(string kind)
    {
        var service = new Edits(); dynamic vm = Create(service); Row(vm).Source = "unsaved";
        if (kind == "failure") service.Result = new(false, null, [], 0, "hết quota");
        if (kind == "exception") service.Error = new IOException("disk full");
        if (kind == "cancel") service.Error = new OperationCanceledException();
        if (kind == "same-id") service.Result = service.Result with { CuesArtifactId = "basis" };
        Assert.False((bool)await vm.SaveAsync(CancellationToken.None)); Assert.True((bool)vm.HasUnsavedChanges);
        Assert.Equal("basis", (string)vm.BaseCuesArtifactId); Assert.False((bool)vm.IsBusy); Assert.Equal("unsaved", (string)Row(vm).Source);
    }

    [Fact]
    public async Task Busy_save_prevents_mutation_double_save_and_close()
    {
        var service = new Edits { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) }; dynamic vm = Create(service);
        Row(vm).Source = "saving"; Task<bool> pending = vm.SaveAsync(CancellationToken.None);
        Assert.True((bool)vm.IsBusy); Row(vm).Source = "discarded mutation"; Assert.False((bool)vm.Undo()); Assert.False((bool)vm.DeleteSelected());
        Assert.False((bool)await vm.SaveAsync(CancellationToken.None)); Assert.False((bool)await vm.ConfirmCloseAsync("discard")); Assert.Equal(1, service.Calls);
        service.Pending.SetResult(service.Result); Assert.True(await pending); Assert.Equal("saving", (string)Row(vm).Source); Assert.False((bool)vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Export_saves_selected_formats_and_dispatches_artifacts_and_close_supports_save_discard_cancel()
    {
        var service = new Edits(); dynamic vm = Create(service); Row(vm).Source = "edit";
        IReadOnlyList<ExportedSubtitle>? exports = null;
        Event(vm, "ExportRequested", (Func<IReadOnlyList<ExportedSubtitle>, Task>)(files => { exports = files; return Task.CompletedTask; }));
        vm.ExportSrt = false; vm.ExportVtt = true; vm.ExportTxt = true;
        await vm.ExportAsync(); Assert.Equal((false, true, true), service.Formats); Assert.Equal(service.Result.Files, exports);
        Row(vm).Source = "new edit"; Assert.False((bool)await vm.ConfirmCloseAsync("cancel")); Assert.True((bool)vm.HasUnsavedChanges);
        Assert.True((bool)await vm.ConfirmCloseAsync("discard")); Assert.True((bool)vm.HasUnsavedChanges);
        service.Result = service.Result with { CuesArtifactId = "version-3" };
        Assert.True((bool)await vm.ConfirmCloseAsync("save")); Assert.False((bool)vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Export_holds_busy_state_until_dialog_and_file_save_finish()
    {
        dynamic vm = Create(); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Event(vm, "ExportRequested", (Func<IReadOnlyList<ExportedSubtitle>, Task>)(_ => release.Task));
        Task exporting = vm.ExportAsync(); Assert.True((bool)vm.IsBusy);
        Assert.False((bool)await vm.ConfirmCloseAsync("discard")); Assert.False((bool)vm.CanSave);
        release.SetResult(); await exporting; Assert.False((bool)vm.IsBusy); Assert.False((bool)vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Desktop_self_check_runs_without_opening_GUI()
    {
        var assembly = ((object)Create()).GetType().Assembly;
        int checks = 0;
        var run = assembly.GetType("NeveMedia.Desktop.Verification.CueEditorVerification", true)!.GetMethod("Run")!;
        await (Task)run.Invoke(null, [(Action<bool, string>)((passed, name) => { Assert.True(passed, name); checks++; })])!;
        Assert.Equal(4, checks);
    }

    [Fact]
    public async Task Unchanged_submillisecond_timestamps_survive_save_and_thousands_of_rows_are_supported()
    {
        var service = new Edits(); dynamic vm = Create(service, [Cue(start: 1_000_123, end: 3_000_456)]);
        Assert.True((bool)await vm.SaveAsync(CancellationToken.None)); Assert.Equal(1_000_123, service.Saved[0].StartUs); Assert.Equal(3_000_456, service.Saved[0].EndUs);
        var cues = Enumerable.Range(0, 4000).Select(i => Cue("cue-" + i, i * 1_000_000L, (i + 1) * 1_000_000L, "line " + i)).ToArray();
        dynamic large = Create(cues: cues, duration: 4_100_000_000); Assert.Equal(4000, Count(large));
        Row(large, 3999).Source = "last line"; Assert.True((bool)large.HasUnsavedChanges); Assert.True((bool)large.Undo()); Assert.False((bool)large.HasUnsavedChanges);
    }
}
