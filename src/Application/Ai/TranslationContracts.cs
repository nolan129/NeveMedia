namespace NeveMedia.Application.Ai;

// M3b translation engines (ADR M3b-0). Local engines run inside the Python worker (NLLB, Qwen3-4B); cloud engines run in the host
// and only ever receive the recognised TEXT (never audio/video). Cloud use is opt-in, needs the user's own API key, and the UI must
// say that text leaves the machine.

public static class TranslationEngines
{
    public const string Nllb = "nllb";            // local, worker, fast, default for live fallback
    public const string Qwen = "qwen";            // local, worker, quality, offline files only (needs ~4.4 GB VRAM, runs after ASR)
    public const string GoogleNmt = "google-nmt"; // cloud, Cloud Translation Basic v2, free 500k chars/month
    public const string Gemini = "gemini-flash-lite"; // cloud, Gemini 3.5 Flash-Lite via Gemini API, optional/future
    public static bool IsLocal(string id) => id is Nllb or Qwen;
    public static bool IsCloud(string id) => id is GoogleNmt or Gemini;
    public static bool IsKnown(string id) => IsLocal(id) || IsCloud(id);
}

/// <summary>Host-side text translator (cloud engines). Never throws for "no key"; throws <see cref="TranslationException"/> with a Vietnamese message.</summary>
public interface ITextTranslator
{
    string EngineId { get; }
    string DisplayName { get; }
    /// <summary>True for cloud engines: recognised text is sent to a third party.</summary>
    bool SendsTextOffDevice { get; }
    /// <param name="previousSourceLines">Up to 2 earlier source cues, context only (engines may ignore it).</param>
    Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage,
        IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default);
}

/// <summary>Standalone local NLLB translation; preserves paragraph order and never installs models.</summary>
public interface ITextTranslationService
{
    Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLanguage,
        string targetLanguage, CancellationToken cancellationToken = default);
}

public sealed class TranslationException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>NoKey, InvalidKey, QuotaExceeded, RateLimited, Network, BadResponse, UnsupportedLanguage.</summary>
    public string Code { get; } = code;
}

/// <summary>Per-engine API keys, stored per Windows user (DPAPI). The key is never logged, never put in a URL, never returned to the UI.</summary>
public interface ITranslationKeyStore
{
    Task<bool> HasKeyAsync(string engineId, CancellationToken cancellationToken = default);
    Task SetKeyAsync(string engineId, string apiKey, CancellationToken cancellationToken = default);
    Task ClearKeyAsync(string engineId, CancellationToken cancellationToken = default);
    /// <summary>For the translators only (Infrastructure). Null when no key is stored.</summary>
    Task<string?> GetKeyAsync(string engineId, CancellationToken cancellationToken = default);
}

public sealed record TranslationUsage(string EngineId, long CharactersThisMonth, long FreeCharactersPerMonth);

/// <summary>Counts characters sent to a cloud engine per calendar month (UTC) so the UI can warn before the free quota ends.</summary>
public interface ITranslationUsageMeter
{
    Task<TranslationUsage> GetAsync(string engineId, CancellationToken cancellationToken = default);
    Task AddAsync(string engineId, int characters, CancellationToken cancellationToken = default);
}

/// <summary>Which engine is used where. Defaults: files = qwen (fallback nllb), live = google-nmt (fallback nllb). Persisted as settings ai.engine.file / ai.engine.live.</summary>
public sealed record TranslationEngineChoice(string FileEngine, string LiveEngine)
{
    public static TranslationEngineChoice Default { get; } = new(TranslationEngines.Qwen, TranslationEngines.GoogleNmt);
}
