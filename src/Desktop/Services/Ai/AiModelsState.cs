using System.Collections.ObjectModel;
using System.ComponentModel;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Desktop.Services.Ai;

/// <summary>One grid row: the immutable <see cref="ModelStatus"/> plus the user's tick for "download all selected".</summary>
public sealed class ModelRow(ModelStatus status) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action? CheckedChanged;
    public ModelStatus Status { get; private set; } = status;
    public ModelDescriptor Descriptor => Status.Descriptor;
    public ModelInstallState State => Status.State;
    public string? Path => Status.Path;
    public double? DownloadFraction => Status.DownloadFraction;
    public string? Error => Status.Error;
    /// <summary>Only models that are not installed (or failed) can be queued for download.</summary>
    public bool CanCheck => Status.Path is null && Status.State is ModelInstallState.NotInstalled or ModelInstallState.Failed;
    private bool isChecked;
    public bool IsChecked
    {
        get => isChecked && CanCheck;
        set
        {
            value &= CanCheck;
            if (isChecked == value) return;
            isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); CheckedChanged?.Invoke();
        }
    }
    internal void Update(ModelStatus value)
    {
        bool was = IsChecked; Status = value; if (!CanCheck) isChecked = false;
        PropertyChanged?.Invoke(this, new(null));
        if (was != IsChecked) CheckedChanged?.Invoke();
    }
}

public sealed class AiModelsState(IModelManager manager, IAiRuntimeProbe probe) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ModelStatus> Models { get; } = [];
    /// <summary>The grid's rows (same models, plus a tick box). Kept in step with <see cref="Models"/>.</summary>
    public ObservableCollection<ModelRow> Rows { get; } = [];
    public int CheckedCount => Rows.Count(r => r.IsChecked);
    public string CheckedLabel => CheckedCount == 0 ? "Tải model đã chọn" : $"Tải {CheckedCount} model đã chọn";
    public bool CanInstallChecked => !IsBusy && CheckedCount > 0;
    public bool CanCheckAny => !IsBusy && Rows.Any(r => r.CanCheck);
    public void CheckAllMissing() { foreach (var row in Rows) row.IsChecked = row.CanCheck; Notify(); }
    public void ClearChecks() { foreach (var row in Rows) row.IsChecked = false; Notify(); }
    /// <summary>Set by the host. Null means this build cannot set up the AI runtime itself.</summary>
    public IAiRuntimeInstaller? RuntimeInstaller { get; set; }
    /// <summary>The installer has run, whatever the outcome: anything that asked for the runtime before should ask again.</summary>
    public event Action? RuntimeChanged;
    public bool RuntimeInstallAvailable => RuntimeInstaller is not null;
    public bool CanInstallRuntime => RuntimeInstaller is not null && !IsBusy;
    public bool IsInstallingRuntime { get; private set; }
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
            RuntimeWarning = result.HasPackageIssues || result.Error is not null || !result.PythonFound;
            RuntimeUpdateCommand = result.HasPackageIssues ? AiRuntimeHealth.UpdateCommand : "";
            Runtime = $"Runtime AI: {(result.HasPackageIssues ? "thiếu gói / sai phiên bản" : result.PythonFound && result.Error is null ? "sẵn sàng" : "cần kiểm tra")} · Python {result.PythonVersion ?? (result.PythonFound ? "đã tìm thấy" : "không tìm thấy")} · CUDA: {(result.CudaAvailable ? "có" : "không khả dụng")} · GPU: {result.GpuName ?? "chưa nhận diện"}";
            if (AiRuntimeHealth.PackageMessage(result) is { } packages) Runtime += "\n" + packages;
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
            await DownloadAsync(id, current, context, "");
            Apply(await manager.ListAsync());
            Status = Models.Any(m => m.Descriptor.Id == id && m.State == ModelInstallState.Installed) ? "Đã tải và xác minh model." : "Model chưa được xác minh hoàn tất.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Status = "Đã hủy tải model."; await ReloadAfterOperation(); }
        catch (Exception error) { Status = "Tải model lỗi: " + error.Message; await ReloadAfterOperation(); }
        finally { IsBusy = false; cancellation.Dispose(); cancellation = null; Notify(); }
    }
    private async Task DownloadAsync(string id, long current, SynchronizationContext? context, string prefix)
    {
        await manager.InstallAsync(id, new CallbackProgress<ModelStatus>(s =>
        {
            void Update() { if (current != operation || !IsBusy || cancellation?.IsCancellationRequested != false) return; Replace(s); Status = $"{prefix}{s.Descriptor.Name}: {s.State} {s.DownloadFraction:P0}"; Notify(); }
            if (context is null || context == SynchronizationContext.Current) Update(); else context.Post(_ => Update(), null);
        }), cancellation!.Token);
        cancellation.Token.ThrowIfCancellationRequested();
        integrity.Remove(id);
    }
    /// <summary>
    /// Downloads every ticked model in one go. The AI worker runs one download at a time, so they go one after another without further
    /// clicks. A failed model does not stop the rest, except a missing runtime, which would fail every model the same way.
    /// </summary>
    public async Task InstallCheckedAsync()
    {
        var ids = Rows.Where(r => r.IsChecked).Select(r => r.Descriptor.Id).ToArray();
        if (IsBusy || ids.Length == 0) return;
        IsBusy = true; cancellation = new(); long current = ++operation; Notify();
        var context = SynchronizationContext.Current; var failures = new List<string>(); int done = 0;
        try
        {
            for (int i = 0; i < ids.Length; i++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                string id = ids[i], name = Models.FirstOrDefault(m => m.Descriptor.Id == id)?.Descriptor.Name ?? id, prefix = $"({i + 1}/{ids.Length}) ";
                Status = prefix + "Đang tải " + name + "…"; Notify();
                try { await DownloadAsync(id, current, context, prefix); done++; }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception error)
                {
                    failures.Add(name + ": " + error.Message);
                    if (error is AiWorkerException { Code: "RuntimeMissing" }) break;
                }
            }
            Apply(await manager.ListAsync());
            Status = failures.Count == 0 ? $"Đã tải và xác minh {done}/{ids.Length} model." : $"Đã tải {done}/{ids.Length} model. Lỗi: " + string.Join(" · ", failures);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Status = $"Đã hủy; đã tải xong {done}/{ids.Length} model."; await ReloadAfterOperation(); }
        catch (Exception error) { Status = "Tải model lỗi: " + error.Message; await ReloadAfterOperation(); }
        finally { IsBusy = false; cancellation?.Dispose(); cancellation = null; Notify(); }
    }
    /// <summary>Creates or repairs the AI runtime (Python venv + packages). Needs Python 3.12 already installed on the machine.</summary>
    public async Task InstallRuntimeAsync()
    {
        if (IsBusy || RuntimeInstaller is not { } installer) return;
        IsBusy = true; IsInstallingRuntime = true; cancellation = new(); long current = ++operation; Status = "Đang chuẩn bị cài runtime AI…"; Notify();
        var context = SynchronizationContext.Current;
        try
        {
            var result = await installer.InstallAsync(new CallbackProgress<string>(text =>
            {
                void Update() { if (current != operation || !IsInstallingRuntime) return; Status = text; Notify(); }
                if (context is null || context == SynchronizationContext.Current) Update(); else context.Post(_ => Update(), null);
            }), cancellation.Token);
            Status = result.Message;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Status = "Đã hủy cài runtime AI. Bấm lại để tiếp tục."; }
        catch (Exception error) { Status = "Cài runtime AI lỗi: " + error.Message; }
        finally { IsInstallingRuntime = false; IsBusy = false; cancellation?.Dispose(); cancellation = null; Notify(); }
        RuntimeChanged?.Invoke();
        await ProbeAsync();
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
    private void Apply(IReadOnlyList<ModelStatus> values) { Models.Clear(); foreach (var value in values) Models.Add(WithIntegrity(value)); SyncRows(); }
    private void Replace(ModelStatus value)
    {
        var old = Models.FirstOrDefault(m => m.Descriptor.Id == value.Descriptor.Id);
        if (old is null) Models.Add(value); else Models[Models.IndexOf(old)] = value;
        if (Rows.FirstOrDefault(r => r.Descriptor.Id == value.Descriptor.Id) is { } row) row.Update(value); else SyncRows();
    }
    private void SyncRows()
    {
        // Same models in the same order (the usual refresh): update in place so the grid keeps its selection and the ticks.
        if (Rows.Count == Models.Count && Rows.Select(r => r.Descriptor.Id).SequenceEqual(Models.Select(m => m.Descriptor.Id)))
        {
            for (int i = 0; i < Rows.Count; i++) Rows[i].Update(Models[i]);
            return;
        }
        var ticked = Rows.Where(r => r.IsChecked).Select(r => r.Descriptor.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var old in Rows) old.CheckedChanged -= Notify;
        Rows.Clear();
        foreach (var model in Models)
        {
            var row = new ModelRow(model); row.CheckedChanged += Notify;
            if (ticked.Contains(model.Descriptor.Id)) row.IsChecked = true;
            Rows.Add(row);
        }
    }
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
