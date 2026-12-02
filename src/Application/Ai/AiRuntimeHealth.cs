namespace NeveMedia.Application.Ai;

public static class AiRuntimeHealth
{
    public const string UpdateCommand = @"workers\ai\Install-AiRuntime.ps1";
    public static string MissingMessage(IEnumerable<string> packages) =>
        $"Runtime AI thiếu gói: {string.Join(", ", packages)}. Chạy {UpdateCommand} để cập nhật.";

    public static string? PackageMessage(AiRuntimeStatus status, Func<string, bool>? required = null)
    {
        required ??= _ => true;
        var missing = status.MissingPackages.Where(required).Select(name =>
            status.PackageRequirements.TryGetValue(name, out var pin) ? $"{name} (cần {pin}, chưa cài)" : name).ToArray();
        var outdated = status.OutdatedPackages.Where(p => required(p.Name))
            .Select(p => $"{p.Name} (cần {p.RequiredVersion}, đang có {p.InstalledVersion})").ToArray();
        if (outdated.Length == 0) return missing.Length == 0 ? null : MissingMessage(missing);
        return (missing.Length == 0 ? "" : $"Runtime AI thiếu gói: {string.Join(", ", missing)}. ") +
            $"Runtime AI sai phiên bản gói: {string.Join(", ", outdated)}. Chạy {UpdateCommand} để cập nhật.";
    }

    /// <summary>All engines use ASR; Qwen alone needs the transformers chat template stack.</summary>
    public static string? StartError(AiRuntimeStatus status, string engine, bool translate)
    {
        return PackageMessage(status, name => name.ToLowerInvariant().Replace('_', '-') switch
        {
            "jinja2" or "transformers" => translate && engine == TranslationEngines.Qwen,
            "sentencepiece" => translate && engine == TranslationEngines.Nllb,
            // CUDA wheels never block the supported CPU fallback.
            var p when p.StartsWith("nvidia-", StringComparison.Ordinal) => false,
            _ => true
        });
    }
}
