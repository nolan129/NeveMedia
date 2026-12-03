using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.ViewModels;

public sealed class TranslationSettingsViewModel : ObservableObject, IDisposable
{
    private readonly Func<Task<TranslationEngineChoice>> load;
    private readonly Func<TranslationEngineChoice, Task> save;
    private TranslationEngineChoice choice = TranslationEngineChoice.Default;
    private TranslationEngineChoice durable = TranslationEngineChoice.Default;
    private Task pending = Task.CompletedTask;
    private string status = "";
    public TranslationSettingsViewModel(ITranslationKeyStore keys, ITranslationUsageMeter meter,
        IEnumerable<ITextTranslator> translators, Func<Task<TranslationEngineChoice>> load,
        Func<TranslationEngineChoice, Task> save, TimeSpan? connectionTimeout = null)
    {
        this.load = load; this.save = save;
        var engines = translators.ToDictionary(t => t.EngineId, StringComparer.Ordinal);
        Google = new(keys, meter, engines[TranslationEngines.GoogleNmt], connectionTimeout);
        Gemini = new(keys, meter, engines[TranslationEngines.Gemini], connectionTimeout);
        Google.PropertyChanged += KeyStateChanged; Gemini.PropertyChanged += KeyStateChanged;
    }
    public string[] FileEngines { get; } = ["Qwen3-4B (khuyến nghị)", "NLLB"];
    public string[] LiveEngines { get; } = ["Google Translate NMT (miễn phí 500.000 ký tự/tháng)", "NLLB (offline)", "Gemini 3.5 Flash-Lite (tùy chọn)"];
    public string FileEngine => choice.FileEngine;
    public string LiveEngine => choice.LiveEngine;
    public int FileEngineIndex
    {
        get => FileEngine == TranslationEngines.Nllb ? 1 : 0;
        set { if (value is 0 or 1) Change(choice with { FileEngine = value == 0 ? TranslationEngines.Qwen : TranslationEngines.Nllb }); }
    }
    public int LiveEngineIndex
    {
        get => LiveEngine switch { TranslationEngines.Nllb => 1, TranslationEngines.Gemini => 2, _ => 0 };
        set { if (value is >= 0 and <= 2) Change(choice with { LiveEngine = value switch { 1 => TranslationEngines.Nllb, 2 => TranslationEngines.Gemini, _ => TranslationEngines.GoogleNmt } }); }
    }
    public CloudTranslationEngineViewModel Google { get; }
    public CloudTranslationEngineViewModel Gemini { get; }
    public GlossaryViewModel? Glossary { get; init; }
    public string Status => status;
    public string LiveStatus => LiveEngine switch
    {
        TranslationEngines.Nllb => "NLLB offline · dùng cho phụ đề trực tiếp.",
        _ when !(LiveEngine == TranslationEngines.GoogleNmt ? Google : Gemini).KeyChecked => "Đang kiểm tra key…",
        _ when !(LiveEngine == TranslationEngines.GoogleNmt ? Google : Gemini).HasKey => "Chưa có key — sẽ dùng NLLB offline",
        _ => "Đã lưu key · sẵn sàng dịch phụ đề trực tiếp."
    };
    public const string PrivacyWarning = "Văn bản đã nhận dạng (không phải âm thanh/video) sẽ được gửi tới Google. Gói miễn phí của Gemini có thể dùng nội dung để cải thiện sản phẩm của Google. Chỉ bật khi anh đồng ý.";
    public async Task InitializeAsync()
    {
        try
        {
            var saved = await Task.Run(load);
            choice = durable = new(TranslationEngines.IsLocal(saved.FileEngine) ? saved.FileEngine : TranslationEngineChoice.Default.FileEngine,
                saved.LiveEngine is TranslationEngines.GoogleNmt or TranslationEngines.Nllb or TranslationEngines.Gemini ? saved.LiveEngine : TranslationEngineChoice.Default.LiveEngine);
            NotifyChoice();
        }
        catch { status = "Không đọc được lựa chọn engine dịch; đang dùng lựa chọn mặc định."; Changed(nameof(Status)); }
        await RefreshAsync();
    }
    public async Task RefreshAsync() { await Google.RefreshAsync(); await Gemini.RefreshAsync(); }
    private void Change(TranslationEngineChoice next)
    {
        if (choice == next) return;
        var before = choice;
        choice = next; status = "Đang lưu lựa chọn…"; NotifyChoice(before);
        var previous = pending;
        pending = PersistAsync();
        async Task PersistAsync()
        {
            await previous;
            TranslationEngineChoice beforeNotification;
            try
            {
                await Task.Run(() => save(next)); durable = next; beforeNotification = choice;
                if (choice == next) status = "Đã lưu lựa chọn engine dịch.";
            }
            catch
            {
                beforeNotification = choice;
                if (choice == next) choice = durable;
                status = "Không lưu được lựa chọn engine dịch. Hãy thử lại.";
            }
            NotifyChoice(beforeNotification);
        }
    }
    private void NotifyChoice(TranslationEngineChoice? before = null)
    {
        if (before?.FileEngine != FileEngine) Changed(nameof(FileEngine));
        if (before?.LiveEngine != LiveEngine) Changed(nameof(LiveEngine));
        foreach (var property in new[] { nameof(FileEngineIndex), nameof(LiveEngineIndex), nameof(LiveStatus), nameof(Status) }) Changed(property);
    }
    private void KeyStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Changed(nameof(LiveStatus));
    public async Task FlushAsync()
    {
        await pending;
        if (Glossary is not null) await Glossary.FlushAsync();
    }
    public void Dispose()
    {
        Google.PropertyChanged -= KeyStateChanged; Gemini.PropertyChanged -= KeyStateChanged;
        Google.Dispose(); Gemini.Dispose();
    }
}
