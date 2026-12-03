using System.Collections.ObjectModel;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class GlossaryViewModel(IGlossaryStore store) : ObservableObject
{
    private GlossaryEntry? selected;
    private bool enabled = true, busy, initialized;
    private string source = "", target = "", sourceLang = "*", targetLang = "*", status = "";
    private bool caseSensitive, wholeWord = true;
    private Task pending = Task.CompletedTask;
    public ObservableCollection<GlossaryEntry> Entries { get; } = [];
    public bool CanEdit => !busy;
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (busy || !Set(ref enabled, value)) return;
            pending = RunAsync(async () =>
            {
                try { await store.SaveAsync(new(value, Entries.ToArray())); Status = "Đã lưu tùy chọn thuật ngữ."; }
                catch { enabled = !value; Changed(nameof(Enabled)); throw; }
            });
        }
    }
    public GlossaryEntry? Selected
    {
        get => selected;
        set
        {
            if (!Set(ref selected, value)) return;
            Source = value?.Source ?? ""; Target = value?.Target ?? "";
            SourceLang = value?.SourceLang ?? "*"; TargetLang = value?.TargetLang ?? "*";
            CaseSensitive = value?.CaseSensitive ?? false; WholeWord = value?.WholeWord ?? true;
        }
    }
    public string Source { get => source; set => Set(ref source, value); }
    public string Target { get => target; set => Set(ref target, value); }
    public string SourceLang { get => sourceLang; set => Set(ref sourceLang, value); }
    public string TargetLang { get => targetLang; set => Set(ref targetLang, value); }
    public bool CaseSensitive { get => caseSensitive; set => Set(ref caseSensitive, value); }
    public bool WholeWord { get => wholeWord; set => Set(ref wholeWord, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public async Task InitializeAsync()
    {
        if (initialized || busy) return;
        await RunAsync(async () =>
        {
            var document = await store.LoadAsync();
            ReplaceEntries(document.Entries); enabled = document.Enabled; Changed(nameof(Enabled));
            initialized = true; Status = $"{Entries.Count}/2000 thuật ngữ. Chọn một mục để sửa.";
        });
    }
    public void NewEntry()
    {
        Selected = null; Source = Target = ""; SourceLang = TargetLang = "*"; CaseSensitive = false; WholeWord = true;
    }
    public Task SaveEntryAsync() => RunAsync(async () =>
    {
        var next = Entries.ToList();
        var entry = new GlossaryEntry(Source, Target, SourceLang, TargetLang, CaseSensitive, WholeWord);
        int index = selected is null ? -1 : next.IndexOf(selected);
        if (index < 0) next.Add(entry); else next[index] = entry;
        var document = Glossary.Validate(new(enabled, next));
        await store.SaveAsync(document);
        ReplaceEntries(document.Entries); NewEntry(); Status = $"Đã lưu · {Entries.Count}/2000 thuật ngữ.";
    });
    // The view confirms multi-delete before calling this method. No confirmation is needed for one row.
    public Task DeleteAsync(IReadOnlyList<GlossaryEntry> entries) => RunAsync(async () =>
    {
        var next = Entries.Except(entries).ToArray();
        await store.SaveAsync(new(enabled, next)); ReplaceEntries(next); NewEntry();
        Status = $"Đã xóa {entries.Count} thuật ngữ.";
    });
    public Task ImportAsync(string csv) => RunAsync(async () =>
    {
        var result = GlossaryCsv.Import(csv, Entries.ToArray());
        var next = Entries.Concat(result.Entries).ToArray();
        await store.SaveAsync(new(enabled, next)); ReplaceEntries(next); NewEntry();
        Status = $"Đã nhập {result.Entries.Count} mục; bỏ qua {result.SkippedRows} dòng lỗi hoặc trùng.";
    });
    public string ExportCsv() => GlossaryCsv.Export(Entries);
    public void ReportFileError() => Status = "Không đọc/ghi được CSV. Hãy chọn file UTF-8 và kiểm tra quyền truy cập.";
    public Task FlushAsync() => pending;
    private void ReplaceEntries(IEnumerable<GlossaryEntry> entries)
    {
        Entries.Clear(); foreach (var entry in entries) Entries.Add(entry);
    }
    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true; Changed(nameof(CanEdit));
        try { await action(); }
        catch (ArgumentException e) { Status = e.Message; }
        catch { Status = "Không lưu được thuật ngữ. Dữ liệu đã lưu trước đó được giữ nguyên."; }
        finally { busy = false; Changed(nameof(CanEdit)); }
    }
}
