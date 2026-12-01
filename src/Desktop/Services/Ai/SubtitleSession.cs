using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Ai;

public enum SubtitleSourceLanguage { Auto, English, Chinese, Vietnamese, Japanese, Korean }
public enum SubtitleTargetLanguage { None, Vietnamese, English, Chinese }
public enum SubtitleProfile { Balanced, Light, Cpu }

/// <summary>UI-independent job state. Call from one synchronization context; worker notifications are marshalled back.</summary>
public sealed class SubtitleSession : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly ISubtitleService service;
    private readonly IModelManager models;
    private readonly IAiRuntimeProbe runtime;
    private CancellationTokenSource? cancellation;
    private long generation;
    private long availabilityGeneration;
    public SubtitleSession(ISubtitleService service, IModelManager models, IAiRuntimeProbe runtime)
    { this.service = service; this.models = models; this.runtime = runtime; }
    public string? SourceArtifactId { get; set; }
    public SubtitleSourceLanguage SourceLanguage { get; set; }
    public SubtitleTargetLanguage TargetLanguage { get; set; }
    public SubtitleProfile Profile { get; set; }
    public string TranslationEngine { get; set; } = TranslationEngines.Nllb;
    public bool ExportSrt { get; set; } = true;
    public bool ExportVtt { get; set; }
    public bool ExportTxt { get; set; }
    public bool IsBusy { get; private set; }
    public bool Completed { get; private set; }
    public string Status { get; private set; } = "Chưa kiểm tra model / runtime.";
    public bool NeedsSetup { get; private set; } = true;
    public SubtitleProgress Progress { get; private set; } = new(0, 0, 0, "Chờ tạo phụ đề");
    public SubtitleResult? Result { get; private set; }
    public string Warning { get; private set; } = "";
    public bool HasWarning => Warning.Length > 0;
    public ObservableCollection<SubtitleCue> Cues { get; } = [];
    public SubtitleRequest CreateRequest()
    {
        if (string.IsNullOrWhiteSpace(SourceArtifactId)) throw new InvalidOperationException("Chưa chọn file nguồn.");
        if (!ExportSrt && !ExportVtt && !ExportTxt) throw new InvalidOperationException("Chọn ít nhất một định dạng SRT/VTT/TXT.");
        if (!TranslationEngines.IsLocal(TranslationEngine)) throw new InvalidOperationException("Chọn Qwen3-4B hoặc NLLB để dịch phụ đề từ file.");
        return new(SourceArtifactId, SourceLanguage switch
        {
            SubtitleSourceLanguage.Auto => "auto", SubtitleSourceLanguage.English => "en", SubtitleSourceLanguage.Chinese => "zh",
            SubtitleSourceLanguage.Vietnamese => "vi", SubtitleSourceLanguage.Japanese => "ja", SubtitleSourceLanguage.Korean => "ko",
            _ => throw new ArgumentOutOfRangeException(nameof(SourceLanguage))
        }, TargetLanguage switch
        {
            SubtitleTargetLanguage.None => null, SubtitleTargetLanguage.Vietnamese => "vi", SubtitleTargetLanguage.English => "en",
            SubtitleTargetLanguage.Chinese => "zh", _ => throw new ArgumentOutOfRangeException(nameof(TargetLanguage))
        }, Profile switch
        {
            SubtitleProfile.Balanced => "balanced", SubtitleProfile.Light => "light", SubtitleProfile.Cpu => "cpu",
            _ => throw new ArgumentOutOfRangeException(nameof(Profile))
        }, ExportSrt, ExportVtt, ExportTxt, TranslationEngine: TranslationEngine);
    }
    public async Task RefreshAvailability(CancellationToken cancellationToken = default)
    {
        var profile = Profile; var target = TargetLanguage; var engine = TranslationEngine;
        long availability = ++availabilityGeneration;
        try
        {
            var probe = await runtime.ProbeAsync(cancellationToken);
            var list = await models.ListAsync(cancellationToken);
            if (availability != availabilityGeneration || profile != Profile || target != TargetLanguage || engine != TranslationEngine) return;
            string required = profile == SubtitleProfile.Balanced ? "turbo" : "small";
            bool asr = list.Any(m => m.State == ModelInstallState.Installed && m.Descriptor.Kind == ModelKind.Asr &&
                (m.Descriptor.Id.Contains(required, StringComparison.OrdinalIgnoreCase) || m.Descriptor.Repository.Contains(required, StringComparison.OrdinalIgnoreCase)));
            bool MatchesEngine(ModelStatus m) => m.Descriptor.Kind == ModelKind.Translation &&
                m.Descriptor.Id.Contains(engine == TranslationEngines.Qwen ? "qwen" : "nllb", StringComparison.OrdinalIgnoreCase);
            bool translation = target == SubtitleTargetLanguage.None || list.Any(m => m.State == ModelInstallState.Installed && MatchesEngine(m));
            // The runtime reports CPU fallback as an informational Error string.
            string? healthError = AiRuntimeHealth.StartError(probe, engine, target != SubtitleTargetLanguage.None);
            bool runtimeUnavailable = !probe.PythonFound || healthError is not null || probe.MissingPackages.Count == 0 && probe.Error is not null &&
                !(!probe.CudaAvailable && probe.Error.StartsWith("Không có CUDA khả dụng; AI dùng CPU.", StringComparison.Ordinal));
            NeedsSetup = runtimeUnavailable || !asr || !translation;
            var missing = new List<string>();
            if (!asr) { var need = list.FirstOrDefault(m => m.Descriptor.Kind == ModelKind.Asr && (m.Descriptor.Id.Contains(required, StringComparison.OrdinalIgnoreCase) || m.Descriptor.Repository.Contains(required, StringComparison.OrdinalIgnoreCase))); missing.Add(need is null ? "Whisper " + required : $"{need.Descriptor.Name} (~{need.Descriptor.DownloadBytes / 1_000_000} MB)"); }
            if (!translation) { var need = list.FirstOrDefault(MatchesEngine); missing.Add(need is null ? engine == TranslationEngines.Qwen ? "model dịch Qwen3-4B (~4,0 GB)" : "model dịch NLLB" : $"{need.Descriptor.Name} (~{need.Descriptor.DownloadBytes / 1_000_000} MB, dùng để dịch)"); }
            var have = list.Where(m => m.State == ModelInstallState.Installed).Select(m => m.Descriptor.Name).ToArray();
            Status = runtimeUnavailable ? healthError ?? probe.Error ?? "Chưa cài runtime Python." :
                missing.Count > 0
                    ? "Còn thiếu: " + string.Join("; ", missing) + ". " + (have.Length > 0 ? "Đã cài: " + string.Join(", ", have) + ". " : "") +
                      "Mở Cài đặt > Model & Tài nguyên để tải" + (!translation ? ", hoặc chọn “Không dịch” để chỉ chép lời." : ".")
                    : "Sẵn sàng tạo phụ đề cục bộ.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { if (availability != availabilityGeneration) return; NeedsSetup = true; Status = "Không kiểm tra được AI: " + error.Message; }
        Notify();
    }
    public Task GenerateAsync() => GenerateAsync(CancellationToken.None);
    public async Task GenerateAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        Result = null; Completed = false; Warning = ""; Cues.Clear();
        SubtitleRequest request;
        try { request = CreateRequest(); }
        catch (Exception error) { Status = error.Message; Notify(); return; }
        // Busy covers the asynchronous preflight, preventing a second request or source change.
        IsBusy = true; cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); long current = ++generation;
        var token = cancellation.Token;
        var context = SynchronizationContext.Current;
        void Deliver(Action action)
        {
            void Apply() { if (generation == current && IsBusy && !token.IsCancellationRequested) { action(); Notify(); } }
            if (context is null || context == SynchronizationContext.Current) Apply(); else context.Post(_ => Apply(), null);
        }
        Progress = new(0, 0, 0, "Kiểm tra model/runtime"); Notify();
        try
        {
            await RefreshAvailability(token); token.ThrowIfCancellationRequested();
            if (NeedsSetup) return;
            Status = "Đang tạo phụ đề…"; Notify();
            var result = await service.GenerateAsync(request,
                new CallbackProgress<SubtitleProgress>(p => Deliver(() =>
                {
                    if (p.Stage.StartsWith("warning:", StringComparison.OrdinalIgnoreCase)) Warning = p.Stage[8..].Trim();
                    else Progress = p with { Fraction = double.IsFinite(p.Fraction) ? Math.Clamp(p.Fraction, 0, 1) : 0 };
                })),
                new CallbackProgress<SubtitleCue>(c => Deliver(() => ReceiveCue(c))), token);
            token.ThrowIfCancellationRequested();
            // Flush final cues if the backend reports them on another context just before returning.
            if (result.Succeeded && result.CuesArtifactId is { Length: > 0 } cueId)
                foreach (var cue in await service.LoadCuesAsync(cueId, token)) ReceiveCue(cue);
            token.ThrowIfCancellationRequested();
            Result = result; Completed = result.Succeeded;
            if (result.Succeeded && !string.IsNullOrWhiteSpace(result.Error)) Warning = result.Error;
            Status = result.Succeeded ? $"Đã tạo {result.CueCount} cue · bản xuất mới, giữ tối thiểu 24 giờ." : result.Error ?? "Tạo phụ đề thất bại.";
            if (Completed) Progress = Progress with { Fraction = 1, Stage = "Hoàn tất", CueCount = result.CueCount };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Status = "Đã hủy. Giữ các cue đã nhận; chưa có bản xuất hoàn tất."; }
        catch (Exception error) { Status = "Không tạo được phụ đề: " + error.Message; }
        finally { IsBusy = false; cancellation.Dispose(); cancellation = null; Notify(); }
    }
    public void Cancel() { if (IsBusy) { cancellation?.Cancel(); Status = "Đang hủy…"; Notify(); } }
    private void ReceiveCue(SubtitleCue cue)
    {
        if (cue.StartUs < 0 || cue.EndUs <= cue.StartUs || string.IsNullOrWhiteSpace(cue.Id) || string.IsNullOrWhiteSpace(cue.SourceText)) return;
        var existing = Cues.FirstOrDefault(c => c.Id == cue.Id);
        if (existing is not null)
        {
            if (existing.Revision >= cue.Revision || existing.EditedByUser) return;
            if (existing.StartUs == cue.StartUs && existing.EndUs == cue.EndUs)
            {
                Cues[Cues.IndexOf(existing)] = cue;
                return;
            }
            Cues.Remove(existing);
        }
        int index = 0;
        while (index < Cues.Count && (Cues[index].StartUs < cue.StartUs || Cues[index].StartUs == cue.StartUs && string.CompareOrdinal(Cues[index].Id, cue.Id) < 0)) index++;
        Cues.Insert(index, cue);
    }
    private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}

public sealed class CallbackProgress<T>(Action<T> callback) : IProgress<T> { public void Report(T value) => callback(value); }
