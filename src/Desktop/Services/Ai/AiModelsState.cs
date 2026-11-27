using System.Collections.ObjectModel;
using System.ComponentModel;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

public sealed class AiModelsState(IModelManager manager, IAiRuntimeProbe probe) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ModelStatus> Models { get; } = [];
    public bool IsBusy { get; private set; }
    public string Status { get; private set; } = "AI chưa kết nối";
    public string Runtime { get; private set; } = "Chưa kiểm tra runtime.";
    private CancellationTokenSource? cancellation;
    private long operation;
    public async Task RefreshAsync()
    {
        try { Apply(await manager.ListAsync()); Status = Models.Count == 0 ? "AI chưa kết nối · chưa có danh mục model." : "Chọn model để tải hoặc xóa. Không tải tự động."; }
        catch (Exception error) { Status = "Không đọc được model: " + error.Message; }
        Notify();
    }
    public async Task ProbeAsync()
    {
        try
        {
            var result = await probe.ProbeAsync();
            Runtime = $"Python: {(result.PythonFound ? result.PythonPath : "không tìm thấy")}\nCUDA: {(result.CudaAvailable ? "có" : "không khả dụng")} · GPU: {result.GpuName ?? "chưa nhận diện"}" + (result.Error is null ? "" : "\nLỗi: " + result.Error);
        }
        catch (Exception error) { Runtime = "Lỗi kiểm tra runtime: " + error.Message; }
        Notify();
    }
    public async Task InstallAsync(string id)
    {
        if (IsBusy) return;
        IsBusy = true; cancellation = new(); long current = ++operation; Notify();
        var context = SynchronizationContext.Current;
        try
        {
            await manager.InstallAsync(id, new CallbackProgress<ModelStatus>(s =>
            {
                void Update() { if (current != operation || !IsBusy || cancellation?.IsCancellationRequested != false) return; Replace(s); Status = $"{s.Descriptor.Name}: {s.State} {s.DownloadFraction:P0}"; Notify(); }
                if (context is null || context == SynchronizationContext.Current) Update(); else context.Post(_ => Update(), null);
            }), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            Apply(await manager.ListAsync());
            Status = Models.Any(m => m.Descriptor.Id == id && m.State == ModelInstallState.Installed) ? "Đã tải và xác minh model." : "Model chưa được xác minh hoàn tất.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Status = "Đã hủy tải model."; await ReloadAfterOperation(); }
        catch (Exception error) { Status = "Tải model lỗi: " + error.Message; await ReloadAfterOperation(); }
        finally { IsBusy = false; cancellation.Dispose(); cancellation = null; Notify(); }
    }
    public async Task RemoveAsync(string id, bool confirmed)
    {
        if (!confirmed || IsBusy) return;
        IsBusy = true; Notify();
        try { await manager.RemoveAsync(id); Apply(await manager.ListAsync()); Status = "Đã xóa model."; }
        catch (Exception error) { Status = "Không xóa được model: " + error.Message; }
        finally { IsBusy = false; Notify(); }
    }
    public void Cancel() => cancellation?.Cancel();
    private async Task ReloadAfterOperation()
    {
        try { Apply(await manager.ListAsync()); }
        catch (Exception error) { Status += " · Không làm mới được danh sách: " + error.Message; }
    }
    private void Apply(IReadOnlyList<ModelStatus> values) { Models.Clear(); foreach (var value in values) Models.Add(value); }
    private void Replace(ModelStatus value)
    { var old = Models.FirstOrDefault(m => m.Descriptor.Id == value.Descriptor.Id); if (old is null) Models.Add(value); else Models[Models.IndexOf(old)] = value; }
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
