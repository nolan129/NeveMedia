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
    public string Description => TranslationEngines.IsCloud(fileEngine())
        ? $"Engine file: {fileEngine()} · Văn bản OCR sẽ được gửi tới dịch vụ cloud."
        : $"Engine file: {fileEngine()} · Dịch local";
    public Task<string> TranslateAsync(string text, string source, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string engine = fileEngine();
        if (cloud.TryGetValue(engine, out var translator))
        {
            if (target == "en") translator = EnglishTranslators.FirstOrDefault(t => t.EngineId == engine) ?? translator;
            return translator.TranslateAsync(text, source, target, [], ct);
        }
        // The current worker protocol has no standalone text-translation command. Do not silently switch engines.
        throw new InvalidOperationException($"Engine file '{engine}' chưa hỗ trợ dịch văn bản OCR độc lập qua worker AI. Chọn Google NMT/Gemini và thêm API key trong Cài đặt > Phụ đề AI > Dịch phụ đề.");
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
