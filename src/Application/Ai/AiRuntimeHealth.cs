namespace NeveMedia.Application.Ai;

public static class AiRuntimeHealth
{
    public const string UpdateCommand = @"workers\ai\Install-AiRuntime.ps1";
    public static string MissingMessage(IEnumerable<string> packages) =>
        $"Runtime AI thiếu gói: {string.Join(", ", packages)}. Chạy {UpdateCommand} để cập nhật.";

    /// <summary>All engines use ASR; Qwen alone needs the transformers chat template stack.</summary>
    public static string? StartError(AiRuntimeStatus status, string engine, bool translate)
    {
        var missing = status.MissingPackages.Where(p =>
            p is "faster-whisper" or "ctranslate2" or "av" or "huggingface_hub" or "tokenizers" or "numpy" ||
            translate && (engine == TranslationEngines.Qwen ? p is "jinja2" or "transformers" :
                engine == TranslationEngines.Nllb && p == "sentencepiece")).ToArray();
        return missing.Length == 0 ? null : MissingMessage(missing);
    }
}
