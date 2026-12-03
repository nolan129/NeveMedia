using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using NeveMedia.Application.Batch;
using NeveMedia.Application.Media;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class BatchViewModel : ObservableObject, IDisposable
{
    private BatchQueue queue;
    private readonly Action<Action> dispatch;
    private bool disposed;
    private string status = "Thêm nhiều file hoặc kéo thả vào đây để bắt đầu.";
    public BatchViewModel(BatchQueue? queue = null, Action<Action>? dispatch = null)
    {
        this.queue = queue ?? new(new UnavailableRunner());
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        this.dispatch = dispatch ?? (action =>
        {
            if (dispatcher is null) action();
            else if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(action);
        });
        this.queue.Changed += QueueChanged;
        AddFilesCommand = new(_ => FilePickerRequested?.Invoke());
        PauseCommand = new(_ => this.queue.SetPaused(!this.queue.IsPaused));
        CancelAllCommand = new(_ => this.queue.CancelAll());
        ClearFinishedCommand = new(_ => this.queue.ClearFinished());
        Refresh();
    }
    public event Action? FilePickerRequested;
    public event Action<string>? OpenOutputRequested;
    public ObservableCollection<BatchRowViewModel> Items { get; } = [];
    public RelayCommand AddFilesCommand { get; }
    public RelayCommand PauseCommand { get; }
    public RelayCommand CancelAllCommand { get; }
    public RelayCommand ClearFinishedCommand { get; }
    public bool IsBusy => queue.IsBusy;
    public string PauseLabel => queue.IsPaused ? "Tiếp tục nhận job" : "Tạm dừng nhận job";
    public string Summary => $"{Items.Count}/100 mục · {Items.Count(i => i.Item.State == BatchState.Running)} đang chạy · {Items.Count(i => i.Item.State == BatchState.Queued)} đang chờ";
    public string Status { get => status; private set => Set(ref status, value); }
    public string PersistenceNotice => "Hàng đợi chỉ dùng trong phiên này; mở lại ứng dụng sẽ có danh sách rỗng. Xóa mục khỏi danh sách không xóa file kết quả.";
    private int kindIndex;
    public int KindIndex { get => kindIndex; set { if (Set(ref kindIndex, value)) { Changed(nameof(IsCompression)); Changed(nameof(IsSubtitle)); } } }
    public bool IsCompression => KindIndex == 0;
    public bool IsSubtitle => KindIndex == 1;
    private int modeIndex;
    public int ModeIndex { get => modeIndex; set { if (Set(ref modeIndex, value)) { Changed(nameof(IsTargetMode)); Changed(nameof(IsQualityMode)); } } }
    public bool IsTargetMode => ModeIndex == 0;
    public bool IsQualityMode => ModeIndex == 1;
    public string TargetMb { get; set; } = "20";
    public int QualityIndex { get; set; } = 1;
    public int FormatIndex { get; set; }
    public int ResolutionIndex { get; set; }
    public int EngineIndex { get; set; }
    public int SourceLanguageIndex { get; set; }
    public int TargetLanguageIndex { get; set; } = 1;
    public int ProfileIndex { get; set; }
    public void Configure(BatchQueue value)
    {
        if (queue.IsBusy) throw new InvalidOperationException("Hãy đợi hàng đợi hiện tại kết thúc.");
        queue.Changed -= QueueChanged; _ = queue.DisposeAsync();
        queue = value; queue.Changed += QueueChanged; Refresh();
    }
    public void AddFiles(IEnumerable<string> paths)
    {
        try
        {
            // Snapshot settings once for the entire selection, including all queued retries.
            BatchCompression? compression = null; BatchSubtitle? subtitle = null;
            if (KindIndex is < 0 or > 1) throw new ArgumentException("Chọn loại công việc hợp lệ.");
            if (IsCompression)
            {
                long? bytes = null;
                if (ModeIndex == 0)
                {
                    bytes = EditorOptions.ParseMegabytes(TargetMb);
                }
                if (ModeIndex is < 0 or > 1 || QualityIndex is < 0 or > 2 || FormatIndex is < 0 or > 3 || ResolutionIndex is < 0 or > 3)
                    throw new ArgumentException("Chọn cấu hình nén hợp lệ.");
                compression = new(ModeIndex == 0 ? CompressMode.TargetSize : CompressMode.Quality, bytes, (QualityPreset)QualityIndex,
                    FormatIndex % 2 == 0 ? VideoCodecChoice.H264 : VideoCodecChoice.H265,
                    FormatIndex < 2 ? ContainerChoice.Mp4 : ContainerChoice.Mkv, ResolutionIndex switch { 1 => 1080, 2 => 720, 3 => 480, _ => null });
            }
            else
            {
                if (EngineIndex is < 0 or > 1 || SourceLanguageIndex is < 0 or > 5 || TargetLanguageIndex is < 0 or > 3 || ProfileIndex is < 0 or > 2)
                    throw new ArgumentException("Chọn cấu hình phụ đề hợp lệ.");
                subtitle = new(EngineIndex == 0 ? TranslationEngines.Nllb : TranslationEngines.Qwen,
                    new[] { "auto", "en", "zh", "vi", "ja", "ko" }[SourceLanguageIndex],
                    new string?[] { null, "vi", "en", "zh" }[TargetLanguageIndex], new[] { "balanced", "light", "cpu" }[ProfileIndex]);
            }
            int added = 0;
            foreach (string path in paths)
            {
                var result = queue.Add(new(path, IsCompression ? BatchKind.Compress : BatchKind.Subtitle, compression, subtitle));
                if (!result.Accepted) { Status = $"Đã thêm {added} mục. " + result.Error; Refresh(); return; }
                added++;
            }
            Status = $"Đã thêm {added} mục. Cấu hình chỉ áp dụng cho các mục vừa thêm."; Refresh();
        }
        catch (Exception error) when (error is ArgumentException or OverflowException) { Status = error.Message; }
    }
    private void QueueChanged() => dispatch(() => { if (!disposed) Refresh(); });
    private void Refresh()
    {
        var snapshot = queue.Items;
        foreach (var row in Items.Where(r => !snapshot.Any(i => i.Id == r.Item.Id)).ToArray()) Items.Remove(row);
        for (int index = 0; index < snapshot.Count; index++)
        {
            var item = snapshot[index]; var row = Items.FirstOrDefault(r => r.Item.Id == item.Id);
            if (row is null)
            {
                row = new(item, () => queue.Cancel(item.Id), () => queue.Retry(item.Id), path => OpenOutputRequested?.Invoke(path));
                Items.Insert(index, row);
            }
            else { row.Update(item); int old = Items.IndexOf(row); if (old != index) Items.Move(old, index); }
        }
        Changed(nameof(IsBusy)); Changed(nameof(Summary)); Changed(nameof(PauseLabel)); CommandManager.InvalidateRequerySuggested();
    }
    public Task ShutdownAsync() => queue.StopAsync();
    public Task CancelAndWaitAsync() => queue.CancelAndWaitAsync();
    public void Dispose() { disposed = true; queue.Changed -= QueueChanged; _ = queue.StopAsync(); }
    private sealed class UnavailableRunner : IBatchJobRunner
    {
        public Task<IDisposable?> AcquireAsync(BatchRequest request, CancellationToken cancellationToken) => Task.FromResult<IDisposable?>(null);
        public Task<BatchResult> RunAsync(BatchRequest request, IProgress<double> progress, CancellationToken cancellationToken) =>
            Task.FromResult(new BatchResult(false, [], "Unavailable", "Hàng đợi chưa kết nối dịch vụ xử lý."));
    }
}

public sealed class BatchRowViewModel : ObservableObject
{
    public BatchItem Item { get; private set; }
    public BatchRowViewModel(BatchItem item, Action cancel, Action retry, Action<string> open)
    {
        Item = item;
        CancelCommand = new(_ => cancel(), _ => Item.State is BatchState.Queued or BatchState.Running);
        RetryCommand = new(_ => retry(), _ => Item.State == BatchState.Failed);
        OpenOutputCommand = new(_ => open(Item.Outputs![0].Path), _ => Item.Outputs?.Count > 0);
    }
    public string Name => Path.GetFileName(Item.Request.SourcePath);
    public string SourcePath => Item.Request.SourcePath;
    public string Kind => Item.Request.Kind == BatchKind.Compress ? "Nén" : "Phụ đề";
    public double Progress => Item.Progress;
    public string State => Item.State switch { BatchState.Queued => "Đang chờ", BatchState.Running => "Đang xử lý", BatchState.Done => "Hoàn tất", BatchState.Failed => "Lỗi", _ => "Đã hủy" };
    public string Error => Item.Error is null ? "" : Item.Error + (Item.ErrorCode is null ? "" : " [" + Item.ErrorCode + "]");
    public string Output => string.Join(Environment.NewLine, Item.Outputs?.Select(o => o.Path) ?? []);
    public RelayCommand CancelCommand { get; }
    public RelayCommand RetryCommand { get; }
    public RelayCommand OpenOutputCommand { get; }
    public void Update(BatchItem value)
    { Item = value; Changed(nameof(Item)); Changed(nameof(Progress)); Changed(nameof(State)); Changed(nameof(Error)); Changed(nameof(Output)); }
}
