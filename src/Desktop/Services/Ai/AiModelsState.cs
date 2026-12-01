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
    public bool RuntimeWarning { get; private set; }
    public string RuntimeUpdateCommand { get; private set; } = "";
    public bool IsVerifying { get; private set; }
    public double VerificationFraction { get; private set; }
    private readonly Dictionary<string, (ModelIntegrity Result, DateTimeOffset At, string? Path)> integrity = new(StringComparer.Ordinal);
    public bool CanVerify(ModelStatus? model) => !IsBusy && model?.Path is not null &&
        (model.State == ModelInstallState.Installed || integrity.TryGetValue(model.Descriptor.Id, out var check) && check.Result.FailedFiles.Count > 0);
    public string IntegrityText(string id) => integrity.TryGetValue(id, out var check)
        ? check.Result.Ok ? $"Toàn vẹn ✓ (lúc {check.At.LocalDateTime:HH:mm:ss dd/MM/yyyy})" : check.Result.Error ?? "Kiểm tra toàn vẹn thất bại."
        : "";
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
            RuntimeWarning = result.MissingPackages.Count > 0 || result.Error is not null || !result.PythonFound;
            RuntimeUpdateCommand = result.MissingPackages.Count > 0 ? AiRuntimeHealth.UpdateCommand : "";
            Runtime = $"Runtime AI: {(result.MissingPackages.Count > 0 ? "thiếu gói" : result.PythonFound && result.Error is null ? "sẵn sàng" : "cần kiểm tra")} · Python {result.PythonVersion ?? (result.PythonFound ? "đã tìm thấy" : "không tìm thấy")} · CUDA: {(result.CudaAvailable ? "có" : "không khả dụng")} · GPU: {result.GpuName ?? "chưa nhận diện"}";
            if (result.MissingPackages.Count > 0) Runtime += "\n" + AiRuntimeHealth.MissingMessage(result.MissingPackages);
            else if (result.Error is not null) Runtime += "\n" + result.Error;
        }
        catch (Exception error) { RuntimeWarning = true; RuntimeUpdateCommand = ""; Runtime = "Lỗi kiểm tra runtime: " + error.Message; }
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
            integrity.Remove(id);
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
        try { await manager.RemoveAsync(id); integrity.Remove(id); Apply(await manager.ListAsync()); Status = "Đã xóa model."; }
        catch (Exception error) { Status = "Không xóa được model: " + error.Message; }
        finally { IsBusy = false; Notify(); }
    }
    public void Cancel() => cancellation?.Cancel();
    public async Task VerifyAsync(string id)
    {
        var model = Models.FirstOrDefault(m => m.Descriptor.Id == id);
        if (model is null || !CanVerify(model)) return;
        IsBusy = true; IsVerifying = true; VerificationFraction = 0;
        cancellation = new(); long current = ++operation;
        Status = $"Đang kiểm tra toàn vẹn {model.Descriptor.Name}…"; Notify();
        var context = SynchronizationContext.Current;
        try
        {
            var result = await manager.VerifyAsync(id, new CallbackProgress<double>(value =>
            {
                void Update()
                {
                    if (current != operation || !IsVerifying || cancellation?.IsCancellationRequested != false) return;
                    VerificationFraction = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : VerificationFraction; Notify();
                }
                if (context is null || context == SynchronizationContext.Current) Update(); else context.Post(_ => Update(), null);
            }), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (result.Ok || result.FailedFiles.Count > 0)
            {
                integrity[id] = (result, DateTimeOffset.Now, model.Path);
                Replace(WithIntegrity(model with { State = ModelInstallState.Installed, Error = null }));
                Status = IntegrityText(id);
            }
            else Status = result.Error ?? "Không kiểm tra được model.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Status = "Đã hủy kiểm tra toàn vẹn."; }
        catch (Exception error) { Status = "Không kiểm tra được model: " + error.Message; }
        finally { IsVerifying = false; IsBusy = false; cancellation.Dispose(); cancellation = null; Notify(); }
    }
    private async Task ReloadAfterOperation()
    {
        try { Apply(await manager.ListAsync()); }
        catch (Exception error) { Status += " · Không làm mới được danh sách: " + error.Message; }
    }
    private ModelStatus WithIntegrity(ModelStatus value)
    {
        if (!integrity.TryGetValue(value.Descriptor.Id, out var check)) return value;
        if (value.Path != check.Path || value.State == ModelInstallState.NotInstalled) { integrity.Remove(value.Descriptor.Id); return value; }
        return !check.Result.Ok && check.Result.FailedFiles.Count > 0 ? value with { State = ModelInstallState.Failed, Error = check.Result.Error } : value;
    }
    private void Apply(IReadOnlyList<ModelStatus> values) { Models.Clear(); foreach (var value in values) Models.Add(WithIntegrity(value)); }
    private void Replace(ModelStatus value)
    { var old = Models.FirstOrDefault(m => m.Descriptor.Id == value.Descriptor.Id); if (old is null) Models.Add(value); else Models[Models.IndexOf(old)] = value; }
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
