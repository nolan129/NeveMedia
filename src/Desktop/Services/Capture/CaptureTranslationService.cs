using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Capture;

public interface ICaptureTranslationService
{
    string Description { get; }
    Task<string> TranslateAsync(string text, string source, string target, CancellationToken ct);
}

/// <summary>Uses the same current file engine, keys, HTTP clients and usage meter as subtitles. Only text crosses this boundary.</summary>
public sealed class CaptureTranslationService(Func<string> fileEngine, IEnumerable<ITextTranslator> translators) : ICaptureTranslationService
{
    private readonly IReadOnlyDictionary<string, ITextTranslator> cloud = translators.ToDictionary(t => t.EngineId);
    public IReadOnlyList<ITextTranslator> EnglishTranslators { get; init; } = [];
    public ITranslationKeyStore? Keys { get; init; }
    public ITextTranslationService? Local { get; init; }
    public string Description => TranslationEngines.IsCloud(fileEngine())
        ? $"Engine file: {fileEngine()} · Có key: gửi văn bản OCR tới cloud; thiếu key: NLLB-600M local."
        : "Dịch bằng NLLB-600M local · Văn bản OCR được xử lý trên máy.";
    public async Task<string> TranslateAsync(string text, string source, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string engine = fileEngine();
        if (TranslationEngines.IsCloud(engine) && cloud.TryGetValue(engine, out var translator) &&
            (Keys is null || await Keys.HasKeyAsync(engine, ct)))
        {
            if (target == "en") translator = EnglishTranslators.FirstOrDefault(t => t.EngineId == engine) ?? translator;
            try { return await translator.TranslateAsync(text, source, target, [], ct); }
            catch (TranslationException error) when (error.Code == "NoKey" && Local is not null)
            { /* The key may have been removed between the check and the call. */ }
        }
        if (Local is null) throw new InvalidOperationException("Dịch NLLB local chưa khả dụng qua worker AI. Kiểm tra Cài đặt > Model & Tài nguyên.");
        return (await Local.TranslateAsync([text], source, target, ct))[0];
    }
}

public static class CaptureTranslationDirection
{
    // OCR LanguageTag is the configured recognition model (vie+eng), not detected language.
    public static string Source(string text, string languageTag)
    {
        string normalized = text.Normalize().ToLowerInvariant();
        if (normalized.Any(c => "ăđơư".Contains(c) || c is >= '\u1ea0' and <= '\u1ef9')) return "vi";
        var words = normalized.Split([' ', '\r', '\n', '.', ',', '!', '?', ':', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Count(w => w is "xin" or "tôi" or "toi" or "bạn" or "ban" or "của" or "cua" or "không" or "khong" or "chào" or "chao" or "tiếng" or "tieng" or "việt" or "viet" or "cảm" or "cam" or "ơn" or "on") >= 2) return "vi";
        if (normalized.Any(c => c is >= '\u3400' and <= '\u9fff')) return "zh";
        return languageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh" : "en";
    }
    public static string Target(string source) => source == "vi" ? "en" : "vi";
}
