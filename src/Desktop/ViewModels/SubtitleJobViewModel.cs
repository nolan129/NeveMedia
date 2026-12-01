using System.IO;
using Microsoft.Win32;
using NeveMedia.Application.Ai;
using NeveMedia.Desktop.Services;
using NeveMedia.Desktop.Services.Ai;
using NeveMedia.Desktop.Services.MediaTools;

namespace NeveMedia.Desktop.ViewModels;

public sealed class SubtitleJobViewModel : ObservableObject
{
    private readonly SubtitleGateway gateway;
    private MediaEditorSource? source;
    private string outputStatus = "";
    private readonly List<RecordingArtifact> outputs = [];
    private SubtitleSession state = null!;
    private ExportedSubtitle? selectedOutput;
    private bool preparing;
    public SubtitleJobViewModel(MainViewModel shell) : this(shell, true) { }
    internal SubtitleJobViewModel(MainViewModel shell, bool registerFileJob)
    {
        gateway = SubtitleGateway.For(shell);
        if (registerFileJob) gateway.Job = this;
        ResetState(); gateway.ConnectionChanged += ConnectionChanged;
        if (gateway.TranslationSettings is { } translation)
            translation.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(TranslationSettingsViewModel.FileEngine) || !CanEdit) return;
                State.TranslationEngine = translation.FileEngine;
                Changed(nameof(TranslationEngineIndex)); Changed(nameof(ResourceHint)); _ = State.RefreshAvailability();
            };
        PickCommand = new(async () =>
        {
            OpenFileDialog dialog = new() { CheckFileExists = true, Filter = "Video / âm thanh|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.mp3;*.wav;*.m4a;*.flac|Mọi file|*.*" };
            if (dialog.ShowDialog() == true) await LoadPath(dialog.FileName);
        }, Fail, () => CanEdit);
        RunCommand = new(GenerateAsync, Fail, () => CanEdit && Connected && source is not null && !gateway.OtherFileJobBusy(this));
        CancelCommand = new RelayCommand(_ => State.Cancel(), _ => State.IsBusy);
        ModelsCommand = new RelayCommand(_ => gateway.OpenModels());
        SaveCommand = new(() => Share(0), Fail, () => HasOutput);
        CopyPathCommand = new(() => Share(1), Fail, () => HasOutput);
        LocationCommand = new(() => Share(2), Fail, () => HasOutput);
        PlayerCommand = new(OpenPlayer, Fail, () => HasOutput && Files.Any(f => f.Format.Equals("srt", StringComparison.OrdinalIgnoreCase)));
        EditCuesCommand = new(async () =>
        {
            if (source is not null && State.Result?.CuesArtifactId is { } id)
                await CueEditorCoordinator.For(shell).OpenAsync(source, id);
        }, Fail, () => CanEditCues);
        ExportVideoCommand = new(async () =>
        {
            if (source is null) return;
            var range = CueEditorPlayerLink.For(shell).SelectedRange(source.Artifact.Path);
            await SubtitledExportCoordinator.For(shell).OpenAsync(source.Artifact.Id, range?.Start, range?.End);
        }, Fail, () => source is not null && State.Result?.CuesArtifactId is not null);
        if (gateway.TakeSource() is { } pending) Load(pending);
    }
    private void ResetState()
    {
        var previous = state;
        if (state is not null) state.PropertyChanged -= StateChanged;
        state = new(gateway.Service, gateway.Models, gateway.Runtime)
        {
            SourceArtifactId = source?.Artifact.Id,
            TranslationEngine = gateway.TranslationSettings?.FileEngine ?? TranslationEngines.Qwen
        };
        if (previous is not null)
        {
            state.SourceLanguage = previous.SourceLanguage; state.TargetLanguage = previous.TargetLanguage; state.Profile = previous.Profile;
            state.ExportSrt = previous.ExportSrt; state.ExportVtt = previous.ExportVtt; state.ExportTxt = previous.ExportTxt;
            state.TranslationEngine = gateway.TranslationSettings?.FileEngine ?? previous.TranslationEngine;
        }
        state.PropertyChanged += StateChanged; Changed(nameof(State));
    }
    private void StateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();
    private void Refresh()
    {
        foreach (var name in new[] { nameof(CanEdit), nameof(CanEditCues), nameof(HasOutput), nameof(Status), nameof(ProgressText), nameof(Files), nameof(SelectedOutput) }) Changed(name);
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
    }
    public SubtitleSession State => state;
    public bool Connected => gateway.Connected;
    public bool CanEdit => !State.IsBusy && !preparing;
    public bool CanEditCues => CanEdit && source is not null && State.Result?.CuesArtifactId is not null && gateway.Service is ISubtitleEditService;
    public bool HasOutput => CanEdit && State.Completed && outputs.Count > 0 && SelectedOutput is not null;
    public string Connection => !Connected ? "AI chưa kết nối" : gateway.Service is FakeSubtitleService ? "GIẢ LẬP AI · chỉ dùng test / render" : "AI cục bộ · file nguồn được giữ nguyên";
    public string Status => outputStatus.Length > 0 ? outputStatus : State.Status;
    public string FileName => source is null ? "Chưa chọn file · kéo thả video hoặc âm thanh vào đây" : Path.GetFileName(source.Artifact.Path);
    public string? SourcePath => source?.Artifact.Path;
    public string FileDetails => source is null ? "Hoặc mở từ Player / File gần đây / Kết quả qua artifactId" :
        $"{(source.Artifact.DurationMicroseconds > 0 ? PlayerPlaybackViewModel.FormatTime(source.Artifact.DurationMicroseconds) : "Chưa đọc thời lượng")} · {(source.Artifact.Width > 0 ? $"{source.Artifact.Width} × {source.Artifact.Height}" : "Âm thanh / chưa đọc độ phân giải")} · {source.Artifact.Bytes / 1_000_000d:0.##} MB";
    public string ProgressText => $"{Stage(State.Progress.Stage)} · {State.Progress.Fraction:P0} · {State.Progress.CueCount} cue · RTF {(State.Progress.RealtimeFactor is { } r ? r.ToString("0.000") : "—")}";
    private static string Stage(string stage) => stage switch { "decode" => "Đọc âm thanh", "vad" => "Tìm giọng nói", "asr" => "Nhận diện", "translate" => "Dịch", _ => stage };
    public string[] Sources { get; } = ["Tự nhận", "Tiếng Anh", "Tiếng Trung", "Tiếng Việt", "Tiếng Nhật", "Tiếng Hàn"];
    public string[] Targets { get; } = ["Không dịch", "Tiếng Việt", "Tiếng Anh", "Tiếng Trung"];
    public string[] Profiles { get; } = ["Cân bằng · turbo / GPU", "Nhẹ · small / GPU hoặc CPU", "CPU · small int8"];
    public string[] TranslationEngineNames { get; } = ["Qwen3-4B – chất lượng cao (chậm hơn, cần ~4,5 GB VRAM)", "NLLB – nhanh"];
    public int TranslationEngineIndex
    {
        get => State.TranslationEngine == TranslationEngines.Nllb ? 1 : 0;
        set
        {
            if (!CanEdit || value is < 0 or > 1) return;
            var engine = value == 0 ? TranslationEngines.Qwen : TranslationEngines.Nllb;
            if (State.TranslationEngine == engine) return;
            State.TranslationEngine = engine;
            Changed(); Changed(nameof(ResourceHint)); _ = State.RefreshAvailability();
        }
    }
    public int SourceIndex { get => (int)State.SourceLanguage; set { State.SourceLanguage = (SubtitleSourceLanguage)value; Changed(); } }
    public int TargetIndex { get => (int)State.TargetLanguage; set { State.TargetLanguage = (SubtitleTargetLanguage)value; Changed(); if (CanEdit) _ = State.RefreshAvailability(); } }
    public int ProfileIndex { get => (int)State.Profile; set { State.Profile = (SubtitleProfile)value; Changed(); Changed(nameof(ResourceHint)); if (CanEdit) _ = State.RefreshAvailability(); } }
    public string ResourceHint => (ProfileIndex switch
    {
        0 => "Turbo: ~1,1 GiB VRAM; RTF ~0,03 trên mẫu TTS PoC. Chưa bảo đảm với âm thanh thật.",
        1 => "Small: ~0,4 GiB VRAM; nhẹ hơn nhưng có thể nhận sai tên/số.",
        _ => "Small int8 CPU: ~0,9 GiB RAM; RTF ~0,1 trên mẫu TTS PoC."
    }) + (State.TranslationEngine == TranslationEngines.Qwen
        ? " Qwen3-4B: cần ~4,5 GB VRAM, dịch sau bước nhận dạng."
        : " Dịch NLLB CPU: ~0,9 GiB RAM, ~0,5 giây/câu.");
    public IReadOnlyList<ExportedSubtitle> Files => State.Completed && outputs.Count > 0 ? State.Result?.Files ?? [] : [];
    public ExportedSubtitle? SelectedOutput { get => selectedOutput; set { selectedOutput = value; Changed(); Changed(nameof(HasOutput)); } }
    public AsyncCommand PickCommand { get; }
    public AsyncCommand RunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ModelsCommand { get; }
    public AsyncCommand SaveCommand { get; }
    public AsyncCommand CopyPathCommand { get; }
    public AsyncCommand LocationCommand { get; }
    public AsyncCommand PlayerCommand { get; }
    public AsyncCommand EditCuesCommand { get; }
    public AsyncCommand ExportVideoCommand { get; }
    public void Load(MediaEditorSource value)
    {
        if (!CanEdit) throw new InvalidOperationException("Đang tạo phụ đề.");
        source = value; ResetState(); outputs.Clear(); selectedOutput = null; outputStatus = "";
        foreach (var name in new[] { nameof(FileName), nameof(SourcePath), nameof(FileDetails), nameof(SourceIndex), nameof(TargetIndex), nameof(ProfileIndex), nameof(TranslationEngineIndex), nameof(ResourceHint) }) Changed(name);
        Refresh();
    }
    public async Task LoadPath(string path, long duration = 0)
    {
        if (!CanEdit) return;
        preparing = true; Refresh();
        try { var resolved = await gateway.ResolvePath(path, duration); preparing = false; Load(resolved); }
        finally { preparing = false; Refresh(); }
    }
    public async Task GenerateAsync()
    {
        if (!Connected || !CanEdit || source is null) return;
        if (gateway.OtherFileJobBusy(this)) { outputStatus = "AI đang bận tạo phụ đề cho file khác. Hãy hủy hoặc chờ hoàn tất."; Refresh(); return; }
        if (gateway.RecordedJobs.IsBusy) { outputStatus = "AI đang bận tạo phụ đề cho bản quay. Hãy hủy hoặc chờ hoàn tất."; Refresh(); return; }
        outputStatus = ""; outputs.Clear(); selectedOutput = null;
        var input = source;
        await State.GenerateAsync();
        if (State.Completed && State.Result is { } result)
        {
            preparing = true; Refresh();
            try
            {
                foreach (var file in result.Files) outputs.Add(await gateway.ValidateOutput(input, file));
                selectedOutput = result.Files.FirstOrDefault();
                if (outputs.Count == 0 && !State.HasWarning) outputStatus = "Không có bản xuất hoàn tất để chia sẻ.";
            }
            catch (Exception error) { outputs.Clear(); selectedOutput = null; outputStatus = error.Message; }
            finally { preparing = false; }
        }
        Refresh();
    }
    private async Task Share(int action)
    {
        if (!HasOutput || source is null || SelectedOutput is null || gateway.Sharing is null) return;
        var output = await gateway.ValidateOutput(source, SelectedOutput);
        var receipt = action switch { 0 => await gateway.Sharing.SaveAs(output), 1 => await gateway.Sharing.CopyPath(output), _ => await gateway.Sharing.OpenLocation(output) };
        outputStatus = receipt.Completed ? receipt.IsSimulated ? "Giả lập chia sẻ · không thay đổi clipboard/file thật." : "Đã thực hiện thao tác với bản xuất mới." : "Đã hủy hoặc chưa hoàn tất thao tác.";
        Refresh();
    }
    private async Task OpenPlayer()
    {
        var srt = Files.FirstOrDefault(f => f.Format.Equals("srt", StringComparison.OrdinalIgnoreCase));
        if (source is not null && srt is not null) await gateway.OpenInPlayer(source, srt);
    }
    private void ConnectionChanged() { if (CanEdit) { ResetState(); outputs.Clear(); selectedOutput = null; outputStatus = ""; Changed(nameof(Connection)); Changed(nameof(Connected)); Refresh(); } }
    public void Fail(Exception error) { outputStatus = error.Message; Refresh(); }
}
