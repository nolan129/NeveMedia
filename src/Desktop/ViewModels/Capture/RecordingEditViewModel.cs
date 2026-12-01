using NeveMedia.Application.Media;
using NeveMedia.Application.Sharing;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Capture;
using NeveMedia.Desktop.Services.MediaTools;

namespace NeveMedia.Desktop.ViewModels.Capture;

public sealed class RecordingEditViewModel : ObservableObject, IDisposable
{
    private readonly MainViewModel shell;
    private readonly MediaEditorGateway gateway;
    private CancellationTokenSource? operation;
    private IDisposable? previewLease;
    private long startUs, endUs;
    private string status = "", format = "mp4";
    private double progress;
    private bool disposed;
    private (long Start, long End, string Format, RecordingArtifact Artifact)? exported;
    public RecordingEditViewModel(MainViewModel shell)
    {
        this.shell = shell; gateway = MediaEditorGateway.For(shell);
        Playback.PropertyChanged += PlaybackChanged;
        RecordingEditorSessions.For(shell).Add(this);
        DownloadCommand = new(() => Share(false), Fail, () => Artifact is not null && !IsBusy);
        CopyCommand = new(() => Share(true), Fail, () => Artifact is not null && !IsBusy);
        OpenPlayerCommand = new RelayCommand(_ => { if (Artifact is { IsSimulated: false } a) shell.OpenMedia(a.Path); }, _ => Artifact is { IsSimulated: false });
        MoreCommand = new RelayCommand(_ => { if (Artifact is { } a) { shell.Result.Load(a); shell.OpenWindow("result"); } }, _ => Artifact is not null);
        CancelCommand = new RelayCommand(_ => operation?.Cancel(), _ => IsBusy);
    }
    public RecordingArtifact? Artifact { get; private set; }
    public PlayerPlaybackViewModel Playback { get; } = new();
    public string Time => $"{RecordingMath.FormatDuration(Playback.Snapshot.PositionUs)} / {RecordingMath.FormatDuration(DurationUs)}";
    private void PlaybackChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(Playback.Time)) Changed(nameof(Time)); }
    public long DurationUs => Math.Max(1, Artifact?.DurationMicroseconds ?? 1);
    public long StartUs { get => startUs; set { if (!IsBusy && Set(ref startUs, Math.Clamp(value, 0, Math.Max(0, EndUs - 1)))) Changed(nameof(SelectionLabel)); } }
    public long EndUs { get => endUs; set { if (!IsBusy && Set(ref endUs, Math.Clamp(value, StartUs + 1, DurationUs))) Changed(nameof(SelectionLabel)); } }
    public string SelectionLabel => $"Đoạn giữ lại: {RecordingMath.FormatDuration(StartUs)} – {RecordingMath.FormatDuration(EndUs)}";
    public string Format { get => format; set { if (!IsBusy && value is "mp4" or "gif") Set(ref format, value); } }
    public string[] Formats { get; } = ["mp4", "gif"];
    public bool IsBusy => operation is not null;
    public bool CanEdit => !IsBusy;
    public string Status { get => status; private set => Set(ref status, value); }
    public double Progress { get => progress; private set => Set(ref progress, value); }
    public AsyncCommand DownloadCommand { get; }
    public AsyncCommand CopyCommand { get; }
    public RelayCommand OpenPlayerCommand { get; }
    public RelayCommand MoreCommand { get; }
    public RelayCommand CancelCommand { get; }
    public void Load(RecordingArtifact artifact, CaptureRecordOptions options)
    {
        if (Artifact is not null) throw new InvalidOperationException("Mỗi trình chỉnh sửa chỉ giữ một bản quay.");
        Artifact = artifact; endUs = DurationUs; format = options.Format;
        Changed(nameof(Artifact)); Changed(nameof(DurationUs)); Changed(nameof(EndUs)); Changed(nameof(Format)); Changed(nameof(SelectionLabel)); Changed(nameof(Time));
    }
    public async Task Enter()
    {
        if (disposed || Artifact is not { IsSimulated: false } a || previewLease is not null) return;
        IDisposable? lease = null;
        try
        {
            if (gateway.AcquirePreview is { } acquire) lease = await acquire(a);
            if (disposed) { lease?.Dispose(); return; }
            previewLease = lease;
            await Playback.Open(a.Path, false);
        }
        catch (Exception error) { lease?.Dispose(); previewLease = null; Fail(error); }
    }
    private async Task Share(bool copy)
    {
        if (disposed || Artifact is not { } original || gateway.Sharing is not { } sharing)
            throw new InvalidOperationException("Dịch vụ chia sẻ chưa sẵn sàng.");
        operation = new(); BusyChanged(); Progress = 0;
        try
        {
            var output = await ExportArtifact(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            using var lease = !output.IsSimulated && gateway.AcquirePreview is { } acquire ? await acquire(output) : null;
            operation.Token.ThrowIfCancellationRequested();
            var receipt = copy ? await sharing.CopyForSend(output) : await sharing.SaveAs(output);
            Status = receipt.Completed ? (copy ? "Đã sao chép file vào clipboard" : "Đã tải về") : "Đã hủy lưu";
            if (receipt.IsSimulated) Status = "Kiểm thử mô phỏng · " + Status;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { Status = "Đã hủy xuất; bản gốc được giữ lại."; }
        finally { operation.Dispose(); operation = null; BusyChanged(); }
    }
    private async Task<RecordingArtifact> ExportArtifact(CancellationToken token)
    {
        var original = Artifact ?? throw new InvalidOperationException("Chưa có bản quay.");
        if (Format != "gif" && StartUs == 0 && EndUs == DurationUs) return original;
        if (exported is { } previous && previous.Start == StartUs && previous.End == EndUs && previous.Format == Format)
            return previous.Artifact;
        if (!gateway.Connected || original.IsSimulated) throw new InvalidOperationException("Cần FFmpeg và bản quay thật để xuất/cắt.");
        Status = Format == "gif" ? "Đang xuất GIF…" : "Đang cắt chính xác…";
        var source = await gateway.Resolve(original.Id);
        var activeOperation = operation;
        var report = new Progress<MediaJobProgress>(p => { if (!disposed && activeOperation is not null && ReferenceEquals(operation, activeOperation)) { Progress = Math.Clamp(p.Fraction, 0, 1); Status = p.Stage; } });
        var result = await gateway.Service.ExportRecordingAsync(new(original.Id, StartUs, EndUs, Format == "gif"), report, token);
        token.ThrowIfCancellationRequested();
        if (!result.Succeeded) throw new InvalidOperationException(result.Error ?? "Không xuất được bản quay.");
        var output = (await gateway.ValidateOutput(source, result)).Artifact;
        exported = (StartUs, EndUs, Format, output); return output;
    }
    public async Task<AfterRecordingResult> RunAutomatic(Func<RecordingArtifact, Task<AfterRecordingResult>> action)
    {
        if (IsBusy || disposed) throw new InvalidOperationException("Trình chỉnh sửa đang bận.");
        operation = new(); BusyChanged();
        try
        {
            var output = await ExportArtifact(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            using var lease = gateway.AcquirePreview is { } acquire ? await acquire(output) : null;
            operation.Token.ThrowIfCancellationRequested();
            var receipt = await action(output);
            Status = receipt.Copied ? "Đã tự sao chép file vào clipboard" : receipt.SavedArtifact is not null ? "Đã tự lưu bản quay" : "";
            return receipt;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { Status = "Đã hủy xuất tự động; có thể tải về hoặc sao chép lại."; return new(false, null); }
        finally { operation.Dispose(); operation = null; BusyChanged(); }
    }
    private void BusyChanged() { Changed(nameof(IsBusy)); Changed(nameof(CanEdit)); System.Windows.Input.CommandManager.InvalidateRequerySuggested(); }
    private void Fail(Exception error) => Status = "Không thực hiện được: " + error.Message;
    public void Dispose()
    {
        if (disposed) return; disposed = true; operation?.Cancel(); Playback.PropertyChanged -= PlaybackChanged; Playback.Dispose(); previewLease?.Dispose(); previewLease = null;
        RecordingEditorSessions.For(shell).Remove(this);
    }
}
