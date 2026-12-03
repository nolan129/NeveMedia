using NeveMedia.Application.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Windows.Tests;

public sealed class GlossaryViewModelTests
{
    private sealed class Store : IGlossaryStore
    {
        public GlossaryDocument Document = GlossaryDocument.Empty;
        public int Reads;
        public bool Fail;
        public Task<GlossaryDocument> LoadAsync(CancellationToken cancellationToken = default)
        { Reads++; return Task.FromResult(Document); }
        public Task SaveAsync(GlossaryDocument document, CancellationToken cancellationToken = default)
        { if (Fail) throw new IOException("private data"); Document = Glossary.Validate(document); return Task.CompletedTask; }
    }
    [Fact] public async Task Lazy_load_add_edit_delete_and_persist_toggle()
    {
        var store = new Store(); var vm = new GlossaryViewModel(store);
        Assert.Equal(0, store.Reads); Assert.True(vm.Enabled); Assert.True(vm.WholeWord); Assert.False(vm.CaseSensitive);
        await vm.InitializeAsync(); await vm.InitializeAsync(); Assert.Equal(1, store.Reads);
        vm.Source = "Aurora"; vm.Target = "Cực Quang"; await vm.SaveEntryAsync();
        Assert.Single(store.Document.Entries);
        vm.Selected = vm.Entries[0]; Assert.Equal("Aurora", vm.Source);
        vm.Target = "Bình Minh"; await vm.SaveEntryAsync(); Assert.Equal("Bình Minh", Assert.Single(vm.Entries).Target);
        vm.Enabled = false; await vm.FlushAsync(); Assert.False(store.Document.Enabled);
        await vm.DeleteAsync(vm.Entries.ToArray()); Assert.Empty(vm.Entries); Assert.Empty(store.Document.Entries);
    }
    [Fact] public async Task Duplicate_validation_csv_report_and_failed_save_preserve_rows()
    {
        var store = new Store(); var vm = new GlossaryViewModel(store); await vm.InitializeAsync();
        vm.Source = "Aurora"; vm.Target = "Cực Quang"; await vm.SaveEntryAsync();
        vm.Source = "Aurora"; vm.Target = "khác"; await vm.SaveEntryAsync();
        Assert.Single(vm.Entries); Assert.Contains("Trùng", vm.Status);
        await vm.ImportAsync(GlossaryCsv.Header + "\nwrong\ncat,mèo,en,vi,false,true");
        Assert.Equal(2, vm.Entries.Count); Assert.Contains("bỏ qua 1", vm.Status);
        Assert.Equal(2, GlossaryCsv.Import(vm.ExportCsv()).Entries.Count);
        store.Fail = true;
        await vm.DeleteAsync(vm.Entries.ToArray()); Assert.Equal(2, vm.Entries.Count);
        vm.Enabled = false; await vm.FlushAsync(); Assert.True(vm.Enabled);
        Assert.DoesNotContain("private data", vm.Status); Assert.True(vm.CanEdit);
    }
}
