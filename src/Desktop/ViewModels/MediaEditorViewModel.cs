using System.Windows.Threading;
using NeveMedia.Application.Media;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.MediaTools;

namespace NeveMedia.Desktop.ViewModels;

public sealed class MediaEditorViewModel : PageViewModel, IDisposable
{
    private readonly MediaEditorGateway gateway;
    private readonly EditorEstimateDebouncer estimates = new();
    private readonly EditorJobSession session = new();
    private readonly DispatcherTimer elapsedTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly System.Diagnostics.Stopwatch elapsed = new();
    private ResultPreviewLease? previewLease;
    private MediaEditorSource? source;
    private RecordingArtifact? output;
    private bool visible, busy, sharing;
    private int tab, targetIndex, qualityIndex = 1, formatIndex, resolutionIndex;
    private bool qualityMode, exact;
    private string customMb = "10", startText = "00:00.000", endText = "00:00.000", status = "", estimate = "", warning = "";
    private double progress;
    private long generation;
    public MediaEditorViewModel(MainViewModel shell) : base(shell)
    {
        gateway = MediaEditorGateway.For(shell); gateway.Editor = this;
        RunCommand = new(Run, Fail, () => source is not null && !IsBusy && Connected);
        CancelCommand = new RelayCommand(_ => { session.Cancel(); Status = "Đang hủy an toàn…"; }, _ => busy);
        MarkInCommand = new RelayCommand(_ => StartUs = Preview.PositionUs, _ => !IsBusy && Preview.HasMedia);
        MarkOutCommand = new RelayCommand(_ => EndUs = Preview.PositionUs, _ => !IsBusy && Preview.HasMedia);
        CopyCommand = Share(a => gateway.Sharing!.CopyForSend(a));
        SaveCommand = Share(a => gateway.Sharing!.SaveAs(a));
        LocationCommand = Share(a => gateway.Sharing!.OpenLocation(a));
        elapsedTimer.Tick += (_, _) => Changed(nameof(Elapsed));
        Preview.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(PlayerPlaybackViewModel.Snapshot)) UpdatePreviewRange(); };
    }
    public PlayerPlaybackViewModel Preview { get; } = new();
    public bool Connected => gateway.Connected;
    public string Connection => Connected ? "Đã kết nối dịch vụ video" : FakeMediaToolsService.Disconnected;
    public bool IsBusy => busy || sharing;
    public bool CanEdit => !IsBusy;
    public bool HasOutput => output is not null;
    public string OutputInfo => output is null ? "Chưa có bản xuất mới." : $"Bản xuất mới: {System.IO.Path.GetFileName(output.Path)} · {output.Bytes / 1_000_000m:0.######} MB · giữ 24 giờ";
    public string? PreviewPath => visible && source?.Artifact is { IsSimulated: false } a && previewLease?.IsHeld == true ? a.Path : null;
    public string SourceName => source is null ? "Chọn video từ Kết quả hoặc Player" : System.IO.Path.GetFileName(source.Artifact.Path);
    public string SourceInfo => source is null ? "Chưa có video nguồn" : $"{EditorTime.Format(source.Artifact.DurationMicroseconds)} · " +
        (source.Artifact.Width > 0 && source.Artifact.Height > 0 ? $"{source.Artifact.Width} × {source.Artifact.Height}" : "Chưa đọc độ phân giải") +
        $"\n{source.Artifact.Bytes / 1_000_000m:0.##} MB · {source.Codec}";
    public long DurationUs => source?.Artifact.DurationMicroseconds ?? 1;
    public int TabIndex { get => tab; set { if (Set(ref tab, value)) { Changed(nameof(RunLabel)); RefreshEstimate(); } } }
    public bool QualityMode { get => qualityMode; set { if (Set(ref qualityMode, value)) { Changed(nameof(TargetMode)); RefreshEstimate(); } } }
    public bool TargetMode { get => !qualityMode; set { if (value) QualityMode = false; } }
    public int TargetIndex { get => targetIndex; set { if (Set(ref targetIndex, value)) { Changed(nameof(CustomTarget)); RefreshEstimate(); } } }
    public bool CustomTarget => TargetIndex == 4;
    public string CustomMb { get => customMb; set { if (Set(ref customMb, value)) RefreshEstimate(); } }
    public int QualityIndex { get => qualityIndex; set { if (Set(ref qualityIndex, value)) RefreshEstimate(); } }
    public int FormatIndex { get => formatIndex; set { if (Set(ref formatIndex, value)) RefreshEstimate(); } }
    public int ResolutionIndex { get => resolutionIndex; set { if (Set(ref resolutionIndex, value)) RefreshEstimate(); } }
    public bool Exact { get => exact; set { if (Set(ref exact, value)) Changed(nameof(Fast)); } }
    public bool Fast { get => !exact; set { if (value) Exact = false; } }
    public string StartText { get => startText; set { if (Set(ref startText, value)) { Changed(nameof(StartUs)); UpdatePreviewRange(); } } }
    public string EndText { get => endText; set { if (Set(ref endText, value)) { Changed(nameof(EndUs)); UpdatePreviewRange(); } } }
    private void UpdatePreviewRange()
    {
        if (EditorTime.TryParse(StartText, out long start) && EditorTime.TryParse(EndText, out long end)) Preview.SelectRange(start, end);
        else Preview.SelectRange(null, null);
    }
    public long StartUs { get => EditorTime.TryParse(StartText, out var us) ? us : 0; set => StartText = EditorTime.Format(Math.Clamp(value, 0, DurationUs)); }
    public long EndUs { get => EditorTime.TryParse(EndText, out var us) ? us : 0; set => EndText = EditorTime.Format(Math.Clamp(value, 0, DurationUs)); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string Estimate { get => estimate; private set => Set(ref estimate, value); }
    public string Warning { get => warning; private set => Set(ref warning, value); }
    public double Progress { get => progress; private set => Set(ref progress, value); }
    public string Elapsed => $"Đã chạy {elapsed.Elapsed:mm\\:ss}";
    public string RunLabel => TabIndex switch { 1 => "Cắt và xuất…", 2 => "Chuyển đổi và xuất…", _ => "Nén và xuất…" };
    public AsyncCommand RunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand MarkInCommand { get; }
    public RelayCommand MarkOutCommand { get; }
    public AsyncCommand CopyCommand { get; }
    public AsyncCommand SaveCommand { get; }
    public AsyncCommand LocationCommand { get; }
    public async Task LoadSource(string artifactId)
    {
        if (IsBusy) throw new InvalidOperationException("Đang xử lý video.");
        var ticket = ++generation;
        var resolved = await gateway.Resolve(artifactId);
        if (ticket == generation) Load(resolved);
    }
    public void Load(MediaEditorSource value, (long Start, long End)? range = null)
    {
        if (IsBusy) throw new InvalidOperationException("Đang xử lý video.");
        ++generation; estimates.Dispose(); ClosePreview(); source = value; output = null;
        StartUs = range?.Start ?? 0; EndUs = range?.End ?? value.Artifact.DurationMicroseconds;
        Status = "Bản xuất luôn là file mới, giữ 24 giờ; video nguồn được giữ nguyên."; Progress = 0;
        Notify(); RefreshEstimate(); if (visible) _ = OpenPreview();
    }
    public void Enter() { visible = true; _ = OpenPreview(); }
    public void Leave() { visible = false; estimates.Dispose(); ClosePreview(); }
    private async Task OpenPreview()
    {
        if (source?.Artifact is not { IsSimulated: false } a || gateway.AcquirePreview is null) return;
        previewLease ??= new(gateway.AcquirePreview);
        try { if (await previewLease.Open(a)) { if (!visible) ClosePreview(); else Changed(nameof(PreviewPath)); } }
        catch (Exception error) { Fail(error); }
    }
    private void ClosePreview() { Preview.Dispose(); previewLease?.Dispose(); Changed(nameof(PreviewPath)); }
    public EditorOptions Options(bool includeTarget = true)
    {
        if (FormatIndex is < 0 or > 3 || ResolutionIndex is < 0 or > 3 || QualityIndex is < 0 or > 2 || TargetIndex is < 0 or > 4)
            throw new ArgumentException("Tùy chọn xuất không hợp lệ.");
        long bytes = !includeTarget || QualityMode ? 10_000_000 : TargetIndex == 4 ? EditorOptions.ParseMegabytes(CustomMb) : new long[] { 10_000_000, 20_000_000, 25_000_000, 50_000_000 }[TargetIndex];
        return new(QualityMode ? CompressMode.Quality : CompressMode.TargetSize, bytes, (QualityPreset)QualityIndex,
            FormatIndex is 1 or 3 ? VideoCodecChoice.H265 : VideoCodecChoice.H264, FormatIndex >= 2 ? ContainerChoice.Mkv : ContainerChoice.Mp4,
            ResolutionIndex switch { 1 => 1080, 2 => 720, 3 => 480, _ => null });
    }
    public void ConnectionChanged() { Changed(nameof(Connected)); Changed(nameof(Connection)); Notify(); RefreshEstimate(); }
    private void RefreshEstimate()
    {
        estimates.Dispose(); Estimate = ""; Warning = "";
        if (source is null || TabIndex != 0 || !Connected || busy) return;
        CompressRequest request;
        try { request = Options().Compress(source.Artifact.Id); }
        catch (Exception error) { Warning = error.Message; return; }
        _ = estimates.Run(ct => gateway.Service.EstimateAsync(request, ct), value =>
        {
            Estimate = $"Ước tính: {value.EstimatedBytes / 1_000_000m:0.##} MB · giảm {value.ReductionPercent:0.#}%";
            Warning = value.BelowQualityFloor ? "Ngân sách quá thấp để giữ chất lượng. Hãy giảm độ phân giải hoặc cắt ngắn video." : EditorOutcome.FriendlyError(value.Warning ?? "");
        }, error => Warning = EditorOutcome.FriendlyError(error.Message));
    }
    private async Task Run()
    {
        if (source is null || IsBusy) return;
        var input = source;
        int selectedTab = TabIndex;
        var options = Options(selectedTab == 0);
        var compress = options.Compress(input.Artifact.Id);
        long start = 0, end = 0;
        if (selectedTab == 1)
        {
            start = EditorTime.Parse(StartText); end = EditorTime.Parse(EndText);
            EditorTime.ValidateRange(start, end, DurationUs);
        }
        var ticket = ++generation;
        estimates.Dispose(); output = null; busy = true; Progress = 0; elapsed.Restart(); elapsedTimer.Start();
        Status = "Đang xử lý…"; Notify();
        var updates = new Progress<MediaJobProgress>(value =>
        {
            if (!busy || ticket != generation) return;
            Progress = double.IsFinite(value.Fraction) ? Math.Clamp(value.Fraction, 0, 1) : 0;
            Status = $"Đang xử lý · {Progress:P0}";
        });
        try
        {
            MediaEditorSource? resolved = null;
            var result = await session.Run(async ct =>
            {
                var completed = await (selectedTab switch
                {
                    1 => gateway.Service.CutAsync(new(input.Artifact.Id, start, end, Exact), updates, ct),
                    2 => gateway.Service.ConvertAsync(new(input.Artifact.Id, options.Codec, options.Container, options.MaxHeight), updates, ct),
                    _ => gateway.Service.CompressAsync(compress, updates, ct)
                });
                ct.ThrowIfCancellationRequested();
                if (completed.Succeeded) resolved = await gateway.ValidateOutput(input, completed);
                return completed;
            });
            output = resolved?.Artifact;
            Status = EditorOutcome.Describe(result, selectedTab == 0 ? compress.TargetBytes : null);
            if (result.Succeeded) Progress = 1;
        }
        catch (OperationCanceledException) { Status = "Đã hủy tác vụ. Video nguồn được giữ nguyên."; }
        catch (Exception error) { Fail(error); }
        finally { busy = false; elapsed.Stop(); elapsedTimer.Stop(); Notify(); }
    }
    private AsyncCommand Share(Func<RecordingArtifact, Task<ShareReceipt>> action) => new(async () =>
    {
        if (output is null) return;
        sharing = true; Notify();
        try { var receipt = await action(output); if (receipt.Completed) Status = receipt.IsSimulated ? "Thao tác giả lập; chưa chia sẻ hay lưu file thật." : "Đã hoàn tất thao tác với bản xuất mới."; }
        finally { sharing = false; Notify(); }
    }, Fail, () => output is not null && gateway.Sharing is not null && !IsBusy);
    private void Fail(Exception error) => Status = "Không thể xử lý video. " + EditorOutcome.FriendlyError(error.Message);
    private void Notify()
    {
        foreach (string property in new[] { nameof(IsBusy), nameof(CanEdit), nameof(HasOutput), nameof(OutputInfo), nameof(SourceName), nameof(SourceInfo), nameof(DurationUs), nameof(PreviewPath), nameof(Elapsed) }) Changed(property);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested(); Shell.SharingActivityChanged();
    }
    public void Dispose() { Leave(); elapsedTimer.Stop(); if (!busy) estimates.Dispose(); }
}
