using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.ViewModels;

// This file deliberately uses only BCL + Application: no Dispatcher, dialog, file IO or player dependency.
public abstract class CueEditorObservable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}

public sealed class CueEditorCommand(Func<Task> action, Func<bool> canExecute) : ICommand
{
    public bool CanExecute(object? parameter) => canExecute();
    public async void Execute(object? parameter) { if (CanExecute(parameter)) await action(); }
    public event EventHandler? CanExecuteChanged;
    internal void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public static class CueEditorTime
{
    public static string Format(long us) => string.Create(CultureInfo.InvariantCulture, $"{us / 60_000_000:00}:{us / 1_000_000 % 60:00}.{us / 1000 % 1000:000}");
    public static bool TryParse(string text, out long us)
    {
        us = 0;
        var parts = text.Split(':', '.');
        if (parts.Length != 3 || parts[0].Length < 2 || parts[1].Length != 2 || parts[2].Length != 3 ||
            parts.Any(p => p.Any(c => c is < '0' or > '9')) ||
            !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long minutes) ||
            !int.TryParse(parts[1], out int seconds) || seconds >= 60 || !int.TryParse(parts[2], out int ms)) return false;
        try { us = checked(checked(minutes * 60 + seconds) * 1_000_000 + ms * 1000); return true; }
        catch (OverflowException) { return false; }
    }
}

internal sealed record CueEditorDraft(SubtitleCue Cue, string Start, string End, string Source, string? Translation)
{
    public static CueEditorDraft From(SubtitleCue cue) => new(cue, CueEditorTime.Format(cue.StartUs), CueEditorTime.Format(cue.EndUs), cue.SourceText, cue.TranslatedText);
    public bool SameText(CueEditorDraft other) => Cue.Id == other.Cue.Id && Start == other.Start && End == other.End &&
        Source == other.Source && Translation == other.Translation && EffectiveStatus == other.EffectiveStatus;
    private SubtitleCueStatus EffectiveStatus => Cue.Status == SubtitleCueStatus.TranslationPending && !string.IsNullOrWhiteSpace(Translation) ? SubtitleCueStatus.Final : Cue.Status;
}

public sealed class CueEditorRow : CueEditorObservable, IDataErrorInfo
{
    private readonly CueEditorViewModel editor;
    private CueEditorDraft draft;
    private string warning = "";
    internal CueEditorRow(CueEditorViewModel editor, CueEditorDraft draft) { this.editor = editor; this.draft = draft; }
    internal CueEditorDraft Draft => draft;
    public string Id => draft.Cue.Id;
    public string Start { get => draft.Start; set => Change(draft with { Start = value }); }
    public string End { get => draft.End; set => Change(draft with { End = value }); }
    public string Source { get => draft.Source; set => Change(draft with { Source = value }); }
    public string? Translation { get => draft.Translation; set => Change(draft with { Translation = value }); }
    public string State => (draft.Cue.EditedByUser || IsModified ? "Đã sửa" : "Chưa sửa") + (draft.Cue.Status switch
    { SubtitleCueStatus.TranslationPending => " · Chờ dịch", SubtitleCueStatus.Gap => " · Khoảng trống", _ => "" });
    public bool IsModified => editor.IsModified(this);
    public string Warning { get => warning; internal set { if (warning != value) { warning = value; Notify(); } } }
    public string Error => string.Join(" ", new[] { this[nameof(Start)], this[nameof(End)], this[nameof(Source)] }.Where(s => s.Length > 0).Distinct());
    public string this[string columnName]
    {
        get
        {
            if (columnName == nameof(Start) && !CueEditorTime.TryParse(Start, out _)) return "Bắt đầu phải có dạng mm:ss.mmm (phút có thể lớn hơn 59).";
            if (columnName == nameof(End) && !CueEditorTime.TryParse(End, out _)) return "Kết thúc phải có dạng mm:ss.mmm.";
            if (columnName == nameof(End) && TryTimes(out long start, out long end))
            {
                if (end <= start) return "Kết thúc phải lớn hơn bắt đầu.";
                if (editor.DurationUs > 0 && end > editor.DurationUs) return "Cue vượt thời lượng nguồn.";
            }
            if (columnName == nameof(Source) && string.IsNullOrWhiteSpace(Source)) return "Chữ gốc không được để trống; dùng Xóa cue để bỏ dòng.";
            return "";
        }
    }
    internal bool TryTimes(out long start, out long end)
    {
        bool validStart = CueEditorTime.TryParse(Start, out start), validEnd = CueEditorTime.TryParse(End, out end);
        // Preserve sub-millisecond precision when a displayed timestamp has not been edited.
        if (Start == CueEditorTime.Format(draft.Cue.StartUs)) start = draft.Cue.StartUs;
        if (End == CueEditorTime.Format(draft.Cue.EndUs)) end = draft.Cue.EndUs;
        return validStart && validEnd;
    }
    internal SubtitleCue ToCue()
    {
        if (Error.Length > 0 || !TryTimes(out long start, out long end)) throw new ArgumentException(Error);
        return draft.Cue with { StartUs = start, EndUs = end, SourceText = Source, TranslatedText = string.IsNullOrWhiteSpace(Translation) ? null : Translation,
            Status = draft.Cue.Status == SubtitleCueStatus.TranslationPending && !string.IsNullOrWhiteSpace(Translation) ? SubtitleCueStatus.Final : draft.Cue.Status };
    }
    internal void Refresh() { Notify(nameof(Error)); Notify(nameof(State)); Notify(nameof(IsModified)); Notify("Item[]"); }
    private void Change(CueEditorDraft next)
    {
        if (editor.IsBusy || next == draft) return;
        editor.BeforeEdit(); draft = next; Notify(null); editor.AfterEdit();
    }
}

public sealed class CueEditorViewModel : CueEditorObservable
{
    private readonly ISubtitleEditService service;
    private readonly int historyLimit;
    private IReadOnlyList<SubtitleCue> baseline;
    private Dictionary<string, SubtitleCue> baselineById;
    private CueEditorDraft[] saved;
    private readonly List<CueEditorDraft[]> undo = [], redo = [];
    private CueEditorDraft[]? editing;
    private HashSet<string> selection = new(StringComparer.Ordinal);
    private bool busy;
    private string status = "", offsetMilliseconds = "0", splitTime = "";
    private int sourceSplitIndex;
    private int? translationSplitIndex;
    private readonly CueEditorCommand[] commands;
    public CueEditorViewModel(ISubtitleEditService service, string baseCuesArtifactId, IReadOnlyList<SubtitleCue> cues,
        long durationUs = 0, int historyLimit = 100)
    {
        this.service = service; BaseCuesArtifactId = baseCuesArtifactId; DurationUs = durationUs;
        this.historyLimit = Math.Clamp(historyLimit, 1, 200);
        baseline = cues.ToArray(); baselineById = baseline.ToDictionary(c => c.Id, StringComparer.Ordinal); saved = cues.Select(CueEditorDraft.From).ToArray();
        Rows = saved.Select(d => new CueEditorRow(this, d)).ToArray();
        MergeCommand = Command(MergeSelected, () => CanChange && selection.Count >= 2);
        SplitCommand = Command(SplitSelected, () => CanChange && selection.Count == 1);
        OffsetCommand = Command(ApplyOffset, () => CanChange && Rows.Count > 0);
        DeleteCommand = Command(DeleteSelected, () => !IsBusy && selection.Count > 0);
        UndoCommand = Command(Undo, () => CanUndo); RedoCommand = Command(Redo, () => CanRedo);
        SaveCommand = new(async () => { await SaveAsync(); }, () => CanSave);
        ExportCommand = new(ExportAsync, () => CanSave && (ExportSrt || ExportVtt || ExportTxt));
        SeekCommand = Command(() => { RequestSeek(); return true; }, () => !IsBusy && SelectedRow is { Error.Length: 0 });
        OpenPlayerCommand = new(() => OpenPlayerRequested?.Invoke(SelectedPositionUs) ?? Task.CompletedTask, () => !IsBusy);
        ExportVideoCommand = new(async () =>
        {
            try { if (ExportVideoRequested is { } export) await export(); }
            catch (Exception error) { Status = "Không thể mở xuất video: " + error.Message; }
        }, () => !IsBusy && ExportVideoRequested is not null);
        commands = [MergeCommand, SplitCommand, OffsetCommand, DeleteCommand, UndoCommand, RedoCommand, SaveCommand, ExportCommand, SeekCommand, OpenPlayerCommand, ExportVideoCommand];
        Refresh();
    }
    public event Action<long>? SeekRequested;
    public event Func<long, Task>? OpenPlayerRequested;
    public event Func<IReadOnlyList<ExportedSubtitle>, Task>? ExportRequested;
    public event Func<Task>? ExportVideoRequested;
    public IReadOnlyList<CueEditorRow> Rows { get; private set; }
    public long DurationUs { get; }
    public string BaseCuesArtifactId { get; private set; }
    public SubtitleResult? LastResult { get; private set; }
    public bool IsBusy => busy;
    public bool CanChange => !IsBusy && !HasErrors;
    public bool CanSave => !IsBusy && !HasErrors;
    public bool HasErrors => Rows.Any(r => r.Error.Length > 0);
    public bool HasWarnings => Rows.Any(r => r.Warning.Length > 0);
    public bool HasUnsavedChanges => !Same(Capture(), saved);
    public bool CanUndo => !IsBusy && (undo.Count > 0 || editing is not null && !Same(editing, Capture()));
    public bool CanRedo => !IsBusy && redo.Count > 0;
    public string Status { get => status; private set { status = value; Notify(); } }
    public string SaveState => IsBusy ? "Đang lưu…" : HasUnsavedChanges ? "Chưa lưu" : "Đã lưu · giữ nguyên phiên bản trước";
    public string ValidationSummary => HasErrors ? "Có lỗi ở các ô thời gian / chữ gốc. Sửa lỗi trước khi lưu." :
        HasWarnings ? "Có cue chồng lấn, ngắn <0,3 giây hoặc dài >12 giây. Vẫn có thể lưu." : $"{Rows.Count} cue · thời gian nguồn";
    public CueEditorRow? SelectedRow => Rows.FirstOrDefault(r => selection.Contains(r.Id));
    public long SelectedPositionUs => SelectedRow is { } row && row.TryTimes(out long start, out _) ? start : 0;
    public string OffsetMilliseconds { get => offsetMilliseconds; set { offsetMilliseconds = value; Notify(); } }
    public string SplitTime { get => splitTime; set { splitTime = value; Notify(); } }
    public int SourceSplitIndex { get => sourceSplitIndex; set { sourceSplitIndex = value; Notify(); } }
    public int? TranslationSplitIndex { get => translationSplitIndex; set { translationSplitIndex = value; Notify(); } }
    private bool exportSrt = true, exportVtt, exportTxt;
    public bool ExportSrt { get => exportSrt; set { exportSrt = value; Notify(); RefreshCommands(); } }
    public bool ExportVtt { get => exportVtt; set { exportVtt = value; Notify(); RefreshCommands(); } }
    public bool ExportTxt { get => exportTxt; set { exportTxt = value; Notify(); RefreshCommands(); } }
    public CueEditorCommand MergeCommand { get; }
    public CueEditorCommand SplitCommand { get; }
    public CueEditorCommand OffsetCommand { get; }
    public CueEditorCommand DeleteCommand { get; }
    public CueEditorCommand UndoCommand { get; }
    public CueEditorCommand RedoCommand { get; }
    public CueEditorCommand SaveCommand { get; }
    public CueEditorCommand ExportCommand { get; }
    public CueEditorCommand SeekCommand { get; }
    public CueEditorCommand OpenPlayerCommand { get; }
    public CueEditorCommand ExportVideoCommand { get; }
    private CueEditorCommand Command(Func<bool> action, Func<bool> enabled) => new(() => { action(); return Task.CompletedTask; }, enabled);
    public void Select(IEnumerable<string> ids)
    {
        selection = ids.Where(id => Rows.Any(r => r.Id == id)).ToHashSet(StringComparer.Ordinal);
        SourceSplitIndex = Math.Max(1, (SelectedRow?.Source.Length ?? 0) / 2); TranslationSplitIndex = null; SplitTime = "";
        Notify(nameof(SelectedRow)); RefreshCommands();
    }
    public void RequestSeek(string? cueId = null)
    {
        var row = cueId is null ? SelectedRow : Rows.FirstOrDefault(r => r.Id == cueId);
        if (row is { Error.Length: 0 } && row.TryTimes(out long position, out _)) SeekRequested?.Invoke(position);
    }
    public void BeginEdit() { if (!IsBusy && editing is null) editing = Capture(); }
    public void CommitEdit()
    {
        if (editing is not { } before) return;
        editing = null;
        if (!Same(before, Capture())) { Push(undo, before); redo.Clear(); }
        Refresh();
    }
    public void CancelEdit()
    {
        if (editing is not { } before || IsBusy) return;
        editing = null; Replace(before); Refresh();
    }
    internal void BeforeEdit() { if (editing is null) { Push(undo, Capture()); redo.Clear(); } }
    internal void AfterEdit() { Status = ""; Refresh(); }
    internal bool IsModified(CueEditorRow row)
    {
        return !baselineById.TryGetValue(row.Id, out var old) || row.Error.Length > 0 || !SubtitleEdits.SameContent(row.ToCue(), old);
    }
    public bool MergeSelected() => Change(() =>
    {
        var indices = Rows.Select((r, i) => (r, i)).Where(p => selection.Contains(p.r.Id)).Select(p => p.i).ToArray();
        if (indices.Length < 2 || indices[^1] - indices[0] + 1 != indices.Length) throw new ArgumentException("Chọn ít nhất hai cue liên tiếp để gộp.");
        var merged = SubtitleTimeline.Merge(indices.Select(i => Rows[i].ToCue()));
        return Rows.Take(indices[0]).Select(r => r.ToCue()).Append(merged).Concat(Rows.Skip(indices[^1] + 1).Select(r => r.ToCue())).ToArray();
    });
    public bool SplitSelected() => Change(() =>
    {
        if (selection.Count != 1 || SelectedRow is not { } row) throw new ArgumentException("Chọn một cue để tách.");
        var cue = row.ToCue();
        if (SourceSplitIndex <= 0 || SourceSplitIndex >= cue.SourceText.Length) throw new ArgumentException("Đặt con trỏ bên trong ô chữ gốc để tách.");
        long at = SplitTime.Length == 0 ? cue.StartUs + (long)((decimal)(cue.EndUs - cue.StartUs) * SourceSplitIndex / cue.SourceText.Length) :
            CueEditorTime.TryParse(SplitTime, out long parsed) ? parsed : throw new ArgumentException("Thời điểm tách phải có dạng mm:ss.mmm.");
        var parts = SubtitleTimeline.Split(cue, at, SourceSplitIndex, TranslationSplitIndex);
        if (parts.Count != 2 || parts.Any(c => string.IsNullOrWhiteSpace(c.SourceText))) throw new ArgumentException("Mỗi phần phải có chữ gốc.");
        return Rows.SelectMany(r => r.Id == cue.Id ? parts : new[] { r.ToCue() }).ToArray();
    });
    public bool ApplyOffset() => Change(() =>
    {
        if (!long.TryParse(OffsetMilliseconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long milliseconds)) throw new ArgumentException("Offset phải là số nguyên mili giây (có thể âm).");
        long delta = checked(milliseconds * 1000);
        var cues = Rows.Select(r => r.ToCue()).ToArray();
        foreach (var cue in cues)
            if (checked(cue.StartUs + delta) < 0 || checked(cue.EndUs + delta) < 1 || DurationUs > 0 && checked(cue.EndUs + delta) > DurationUs)
                throw new ArgumentException("Offset làm cue âm hoặc vượt thời lượng nguồn; chưa thay đổi cue nào.");
        return SubtitleTimeline.Offset(cues, delta);
    });
    public bool DeleteSelected()
    {
        if (IsBusy || selection.Count == 0) return false;
        CommitEdit(); Push(undo, Capture()); redo.Clear();
        Replace(Rows.Where(r => !selection.Contains(r.Id)).Select(r => r.Draft).ToArray()); selection.Clear(); Refresh(); return true;
    }
    private bool Change(Func<IReadOnlyList<SubtitleCue>> action)
    {
        if (!CanChange) return false;
        CommitEdit();
        try
        {
            var next = action().Select(CueEditorDraft.From).ToArray();
            if (Same(Capture(), next)) return false;
            Push(undo, Capture()); redo.Clear(); Replace(next); Status = ""; Refresh(); return true;
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { Status = e is OverflowException ? "Giá trị vượt giới hạn thời gian / revision." : e.Message; return false; }
    }
    public bool Undo()
    {
        if (IsBusy) return false;
        CommitEdit(); if (undo.Count == 0) return false;
        Push(redo, Capture()); var previous = undo[^1]; undo.RemoveAt(undo.Count - 1); Replace(previous); Status = ""; Refresh(); return true;
    }
    public bool Redo()
    {
        if (IsBusy || redo.Count == 0) return false;
        CommitEdit(); if (redo.Count == 0) return false;
        Push(undo, Capture()); var next = redo[^1]; redo.RemoveAt(redo.Count - 1); Replace(next); Status = ""; Refresh(); return true;
    }
    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
        CommitEdit(); if (!CanSave) return false;
        busy = true; Refresh();
        try
        {
            var prepared = SubtitleEdits.Prepare(Rows.Select(r => r.ToCue()).ToArray(), baseline, DurationUs);
            var result = await service.SaveEditsAsync(BaseCuesArtifactId, prepared, ExportSrt, ExportVtt, ExportTxt, ct);
            if (!result.Succeeded || string.IsNullOrWhiteSpace(result.CuesArtifactId) || result.CuesArtifactId == BaseCuesArtifactId)
            { Status = result.Error ?? "Dịch vụ chưa tạo bản phụ đề mới; thay đổi chưa được lưu."; return false; }
            BaseCuesArtifactId = result.CuesArtifactId; LastResult = result; baseline = prepared; baselineById = baseline.ToDictionary(c => c.Id, StringComparer.Ordinal);
            Replace(prepared.Select(CueEditorDraft.From).ToArray()); saved = Capture();
            Status = "Đã lưu bản mới · phiên bản trước được giữ nguyên."; return true;
        }
        catch (OperationCanceledException) { Status = "Đã hủy lưu; thay đổi chưa được lưu."; return false; }
        catch (Exception e) { Status = "Không lưu được phụ đề: " + e.Message; return false; }
        finally { busy = false; Refresh(); Notify(nameof(LastResult)); Notify(nameof(BaseCuesArtifactId)); }
    }
    public async Task ExportAsync()
    {
        if (!(ExportSrt || ExportVtt || ExportTxt)) { Status = "Chọn ít nhất một định dạng xuất."; return; }
        if (!await SaveAsync() || LastResult is null) return;
        busy = true; Refresh();
        try { if (ExportRequested is { } export) await export(LastResult.Files); }
        catch (Exception e) { Status = "Đã lưu bản mới, nhưng chưa xuất được file: " + e.Message; }
        finally { busy = false; Refresh(); }
    }
    public Task<bool> ConfirmCloseAsync(string choice) => choice switch
    {
        "save" => SaveAsync(), "discard" => Task.FromResult(!IsBusy), _ => Task.FromResult(false)
    };
    private CueEditorDraft[] Capture() => Rows.Select(r => r.Draft).ToArray();
    private static bool Same(CueEditorDraft[] a, CueEditorDraft[] b) => a.Length == b.Length && a.Zip(b).All(pair => pair.First.SameText(pair.Second));
    private void Replace(CueEditorDraft[] drafts)
    {
        Rows = drafts.Select(d => new CueEditorRow(this, d)).ToArray();
        selection.IntersectWith(Rows.Select(r => r.Id)); Notify(nameof(Rows)); Notify(nameof(SelectedRow));
    }
    private void Push(List<CueEditorDraft[]> history, CueEditorDraft[] snapshot)
    { history.Add(snapshot); if (history.Count > historyLimit) history.RemoveAt(0); }
    private void RefreshCommands() { if (commands is not null) foreach (var command in commands) command.Refresh(); }
    private void Refresh()
    {
        var warnings = Rows.ToDictionary(r => r.Id, _ => new List<string>(), StringComparer.Ordinal);
        var valid = new List<(CueEditorRow Row, long Start, long End)>();
        foreach (var row in Rows)
        {
            if (row.TryTimes(out long start, out long end) && end > start)
            {
                if (end - start < 300_000) warnings[row.Id].Add("Ngắn <0,3 giây");
                if (end - start > 12_000_000) warnings[row.Id].Add("Dài >12 giây");
                valid.Add((row, start, end));
            }
        }
        (CueEditorRow Row, long Start, long End)? furthest = null;
        foreach (var item in valid.OrderBy(i => i.Start))
        {
            if (furthest is { } previous && item.Start < previous.End)
            { warnings[item.Row.Id].Add("Chồng lấn"); warnings[previous.Row.Id].Add("Chồng lấn"); }
            if (furthest is null || item.End > furthest.Value.End) furthest = item;
        }
        foreach (var row in Rows) { row.Warning = string.Join(" · ", warnings[row.Id].Distinct()); row.Refresh(); }
        foreach (string name in new[] { nameof(IsBusy), nameof(CanChange), nameof(CanSave), nameof(HasErrors), nameof(HasWarnings), nameof(HasUnsavedChanges), nameof(CanUndo), nameof(CanRedo), nameof(SaveState), nameof(ValidationSummary) }) Notify(name);
        RefreshCommands();
    }
}
