using System.Diagnostics;
using NeveMedia.Application.Ai;
using NeveMedia.Application.Media;

namespace NeveMedia.Desktop.ViewModels;

public sealed record SubtitledExportSnapshot(string SourceArtifactId, string CuesArtifactId,
    IReadOnlyList<SubtitleCue> Cues, long DurationUs, bool HasUnsavedChanges = false);

/// <summary>UI state only. Source resolution, validation and sharing are supplied by the coordinator.</summary>
public sealed class SubtitledExportViewModel : CueEditorObservable
{
    private readonly IMediaToolsService service;
    private readonly Func<CancellationToken, Task<SubtitledExportSnapshot>> reload;
    private readonly Func<Task<bool>> confirmSaved;
    private readonly Func<MediaJobResult, Task> validate;
    private readonly Func<MediaJobResult, string, Task> useOutput;
    private readonly Stopwatch elapsed = new();
    private CancellationTokenSource? cancellation;
    private SubtitledExportSnapshot snapshot;
    private MediaJobResult? result;
    private bool busy, sharing;
    private int kindIndex, textIndex, fontSize = 5, margin = 6, heightIndex, codecIndex, qualityIndex = 1, containerIndex;
    private bool box = true, selectedRange, exactSoftCut;
    private string status = "Bản xuất luôn là file mới; video nguồn được giữ nguyên.";
    private double progress;
    private long generation;
    private readonly CueEditorCommand[] commands;

    public SubtitledExportViewModel(IMediaToolsService service, SubtitledExportSnapshot snapshot,
        Func<CancellationToken, Task<SubtitledExportSnapshot>> reload, Func<Task<bool>> confirmSaved,
        Func<MediaJobResult, Task> validate, Func<MediaJobResult, string, Task> useOutput,
        long? startUs = null, long? endUs = null)
    {
        this.service = service; this.snapshot = snapshot with { Cues = snapshot.Cues.ToArray() };
        this.reload = reload; this.confirmSaved = confirmSaved; this.validate = validate; this.useOutput = useOutput;
        if (startUs is >= 0 && endUs > startUs && endUs <= snapshot.DurationUs) Range = (startUs.Value, endUs.Value);
        textIndex = HasTranslation ? 1 : 0;
        RunCommand = new(RunAsync, () => CanExport);
        CancelCommand = new(() => { Cancel(); return Task.CompletedTask; }, () => busy && cancellation?.IsCancellationRequested == false);
        PlayerCommand = Action("player"); CopyCommand = Action("copy"); SaveCommand = Action("save"); LocationCommand = Action("location");
        commands = [RunCommand, CancelCommand, PlayerCommand, CopyCommand, SaveCommand, LocationCommand];
    }
    public (long Start, long End)? Range { get; }
    public string SourceName { get; init; } = "";
    public bool HasRange => Range.HasValue;
    public string RangeLabel => Range is { } r ? $"Đoạn đang chọn: {CueEditorTime.Format(r.Start)} – {CueEditorTime.Format(r.End)}" : "Chưa chọn đoạn trong Player";
    public bool IsBusy => busy || sharing;
    public bool CanEdit => !IsBusy;
    public bool IsBurnIn => KindIndex == 0;
    public bool HasTranslation => snapshot.Cues.Any(c => !string.IsNullOrWhiteSpace(c.TranslatedText));
    public bool CanSelectRange => HasRange;
    public bool ShowSoftCutOptions => !IsBurnIn && UseSelectedRange;
    public bool ExactSoftCut { get => exactSoftCut; set { if (!IsBusy) { exactSoftCut = value; Refresh(); } } }
    public bool FastSoftCut { get => !exactSoftCut; set { if (value && !IsBusy) { exactSoftCut = false; Refresh(); } } }
    public bool HasOutput => result is { Succeeded: true };
    public MediaJobResult? Result => result;
    public string SavedInfo => $"Dùng bản phụ đề đã lưu mới nhất ({snapshot.Cues.Count} cue). " +
        (snapshot.HasUnsavedChanges ? "Editor có thay đổi chưa lưu: khi xuất sẽ hỏi xác nhận dùng bản đã lưu; bản nháp được giữ nguyên." : "Thay đổi trong editor phải được lưu để xuất.");
    public string Warning => !IsBurnIn && ContainerIndex == 0 ? "MP4: track phụ đề chỉ hiện ở một số trình phát; dùng MKV hoặc burn-in nếu cần chắc chắn" : "";
    public string SoftRangeHint => IsBurnIn ? "" : !UseSelectedRange
        ? "Nhúng track giữ nguyên hình và xuất cả video. Có thể giới hạn theo đoạn đang chọn."
        : ExactSoftCut ? "Mã hóa lại đoạn bằng H.264 chất lượng cân bằng; phụ đề được cắt và dịch về đầu đoạn đã chọn."
        : "Không mã hóa lại hình; đầu/cuối có thể lệch vài giây theo keyframe. Phụ đề được điều chỉnh theo mốc cắt thực tế.";
    public string BlockReason => snapshot.Cues.Count == 0 ? "Chưa có cue phụ đề đã lưu để xuất video." :
        TextIndex is < 0 or > 2 || TextIndex != 0 && !HasTranslation ? "Chưa có bản dịch; hãy chọn nội dung Gốc." :
        KindIndex is < 0 or > 1 || ContainerIndex is < 0 or > 1 ? "Kiểu xuất hoặc container không hợp lệ." :
        IsBurnIn && (FontSizePercent is < 3 or > 8 || MarginBottomPercent is < 0 or > 30 || HeightIndex is < 0 or > 3 || CodecIndex is < 0 or > 1 || QualityIndex is < 0 or > 2)
            ? "Cỡ chữ phải từ 3–8%, lề dưới từ 0–30%; kiểm tra tùy chọn burn-in." :
        UseSelectedRange && (!CanSelectRange || Range!.Value.End > snapshot.DurationUs) ? "Không có khoảng thời gian hợp lệ để xuất." : "";
    public bool CanExport => !IsBusy && BlockReason.Length == 0;
    public int KindIndex { get => kindIndex; set { if (IsBusy) return; kindIndex = value; if (!IsBurnIn) containerIndex = 1; Refresh(); } }
    public int TextIndex { get => textIndex; set { if (!IsBusy) { textIndex = value; Refresh(); } } }
    public int FontSizePercent { get => fontSize; set { if (!IsBusy) { fontSize = value; Refresh(); } } }
    public int MarginBottomPercent { get => margin; set { if (!IsBusy) { margin = value; Refresh(); } } }
    public bool OutlineBox { get => box; set { if (!IsBusy) { box = value; Refresh(); } } }
    public int HeightIndex { get => heightIndex; set { if (!IsBusy) { heightIndex = value; Refresh(); } } }
    public int CodecIndex { get => codecIndex; set { if (!IsBusy) { codecIndex = value; Refresh(); } } }
    public int QualityIndex { get => qualityIndex; set { if (!IsBusy) { qualityIndex = value; Refresh(); } } }
    public int ContainerIndex { get => containerIndex; set { if (!IsBusy) { containerIndex = value; Refresh(); } } }
    public bool UseSelectedRange { get => selectedRange; set { if (!IsBusy) { selectedRange = value; Refresh(); } } }
    public string Status => status;
    public double Progress => progress;
    public string Elapsed => $"Đã chạy {elapsed.Elapsed:mm\\:ss}";
    public string OutputInfo => HasOutput ? $"Đây là bản mới · dung lượng thực đo: {result!.ActualBytes / 1_000_000m:0.######} MB · giữ 24 giờ" : "Chưa có bản xuất hoàn tất.";
    public CueEditorCommand RunCommand { get; }
    public CueEditorCommand CancelCommand { get; }
    public CueEditorCommand PlayerCommand { get; }
    public CueEditorCommand CopyCommand { get; }
    public CueEditorCommand SaveCommand { get; }
    public CueEditorCommand LocationCommand { get; }
    public BurnInRequest CreateBurnInRequest()
    {
        EnsureOptions();
        return new(snapshot.SourceArtifactId, snapshot.Cues.ToArray(), (SubtitleTextMode)TextIndex,
            new(FontSizePercentOfHeight: FontSizePercent, OutlineBox: OutlineBox, MarginBottomPercent: MarginBottomPercent),
            (VideoCodecChoice)CodecIndex, (ContainerChoice)ContainerIndex,
            HeightIndex switch { 1 => 1080, 2 => 720, 3 => 480, _ => null },
            UseSelectedRange ? Range!.Value.Start : null, UseSelectedRange ? Range!.Value.End : null, (QualityPreset)QualityIndex);
    }
    public SoftSubtitleRequest CreateSoftRequest()
    {
        EnsureOptions();
        return new(snapshot.SourceArtifactId, snapshot.Cues.ToArray(), (SubtitleTextMode)TextIndex, (ContainerChoice)ContainerIndex,
            StartUs: UseSelectedRange ? Range!.Value.Start : null, EndUs: UseSelectedRange ? Range!.Value.End : null,
            Exact: ExactSoftCut);
    }
    private void EnsureOptions() { if (BlockReason.Length > 0) throw new ArgumentException(BlockReason); }
    public async Task RunAsync()
    {
        if (!CanExport) return;
        busy = true; result = null; progress = 0; status = "Đang đọc bản phụ đề đã lưu mới nhất…";
        using var work = new CancellationTokenSource(); cancellation = work;
        long ticket = ++generation; elapsed.Restart(); Refresh();
        try
        {
            snapshot = await reload(work.Token);
            snapshot = snapshot with { Cues = snapshot.Cues.ToArray() }; Refresh();
            EnsureOptions();
            if (snapshot.HasUnsavedChanges && !await confirmSaved()) { status = "Chưa xuất. Hãy lưu trong editor hoặc xác nhận xuất bản đã lưu."; return; }
            work.Token.ThrowIfCancellationRequested();
            var updates = new Progress<MediaJobProgress>(p =>
            {
                if (!busy || ticket != generation || work.IsCancellationRequested) return;
                progress = double.IsFinite(p.Fraction) ? Math.Clamp(p.Fraction, 0, 1) : 0;
                status = $"Đang xuất · {progress:P0}"; Refresh();
            });
            bool burnIn = IsBurnIn;
            var burn = burnIn ? CreateBurnInRequest() : null;
            var soft = burnIn ? null : CreateSoftRequest();
            status = "Đang xuất video…"; Refresh();
            var completed = await Task.Run(() => burnIn ? service.BurnInAsync(burn!, updates, work.Token) : service.AddSoftSubtitleAsync(soft!, updates, work.Token));
            work.Token.ThrowIfCancellationRequested();
            if (completed.Succeeded)
            {
                await validate(completed);
                result = completed; progress = 1;
            }
            else result = completed;
            status = EditorOutcome.Describe(completed, null);
            if (completed.Succeeded && !string.IsNullOrWhiteSpace(completed.Error)) status += " " + completed.Error;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { status = "Đã hủy xuất. Video nguồn được giữ nguyên."; progress = 0; }
        catch (Exception e) { status = "Không thể xuất video. " + EditorOutcome.FriendlyError(e.Message); }
        finally { ++generation; cancellation = null; busy = false; elapsed.Stop(); Refresh(); }
    }
    public void Cancel()
    {
        if (cancellation is not { } work) return;
        status = "Đang hủy an toàn…"; Refresh();
        // Cancellation can finish the awaiting job inline; publish the pending state first.
        work.Cancel();
    }
    public void RefreshElapsed() => Notify(nameof(Elapsed));
    private CueEditorCommand Action(string action) => new(async () =>
    {
        if (result is not { Succeeded: true } output || IsBusy) return;
        sharing = true; Refresh();
        try { await useOutput(output, action); }
        catch (Exception e) { status = "Không thể dùng bản xuất. " + EditorOutcome.FriendlyError(e.Message); }
        finally { sharing = false; Refresh(); }
    }, () => HasOutput && !IsBusy);
    private void Refresh() { Notify(null); if (commands is not null) foreach (var command in commands) command.Refresh(); }
}
