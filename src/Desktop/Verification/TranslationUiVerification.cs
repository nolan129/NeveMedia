using NeveMedia.Application.Ai;
using NeveMedia.Desktop.ViewModels;

namespace NeveMedia.Desktop.Verification;

internal static class TranslationUiVerification
{
    public static async Task Run(Action<bool, string> check)
    {
        var keys = new Keys(); var usage = new Usage(); var google = new Translator(TranslationEngines.GoogleNmt);
        TranslationEngineChoice saved = TranslationEngineChoice.Default;
        using var settings = new TranslationSettingsViewModel(keys, usage, [google, new Translator(TranslationEngines.Gemini)],
            () => Task.FromResult(saved), value => { saved = value; return Task.CompletedTask; });
        await settings.InitializeAsync();
        check(settings.FileEngine == TranslationEngines.Qwen && settings.LiveEngine == TranslationEngines.GoogleNmt, "translation defaults: Qwen file / Google live");
        check(google.Calls == 0 && settings.LiveStatus == "Chưa có key — sẽ dùng NLLB offline", "translation cloud never activates during startup");
        check(settings.Google.NearQuota, "translation quota warns at 80 percent");
        await settings.Google.SaveKeyAsync("fixture-translation-key-123456");
        check(settings.Google.HasKey && settings.Google.KeyStatus == "Đã lưu", "translation key stores only its presence in UI");
        await settings.Google.TestConnectionAsync();
        check(settings.Google.Status.Contains("Xin chào.", StringComparison.Ordinal) && google.Calls == 1, "translation connection uses explicit fake interface only");
        await settings.Google.DeleteKeyAsync();
        check(!settings.Google.HasKey && keys.Value is null, "translation key deletion updates fallback label");
        settings.FileEngineIndex = 1; settings.LiveEngineIndex = 1; await settings.FlushAsync();
        check(saved == new TranslationEngineChoice(TranslationEngines.Nllb, TranslationEngines.Nllb), "translation choices persist together");
        check(CloudTranslationEngineViewModel.ErrorMessage("InvalidKey").Contains("không hợp lệ", StringComparison.Ordinal), "translation errors use Vietnamese code mapping");
    }
    private sealed class Keys : ITranslationKeyStore
    {
        public string? Value;
        public Task<bool> HasKeyAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(Value is not null);
        public Task SetKeyAsync(string engineId, string apiKey, CancellationToken cancellationToken = default) { Value = apiKey; return Task.CompletedTask; }
        public Task ClearKeyAsync(string engineId, CancellationToken cancellationToken = default) { Value = null; return Task.CompletedTask; }
        public Task<string?> GetKeyAsync(string engineId, CancellationToken cancellationToken = default) => throw new InvalidOperationException("The UI must not retrieve keys.");
    }
    private sealed class Usage : ITranslationUsageMeter
    {
        public Task<TranslationUsage> GetAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(new TranslationUsage(engineId, 400_000, 500_000));
        public Task AddAsync(string engineId, int characters, CancellationToken cancellationToken = default) => throw new InvalidOperationException("No real cloud usage in self-check.");
    }
    private sealed class Translator(string engineId) : ITextTranslator
    {
        public int Calls;
        public string EngineId => engineId;
        public string DisplayName => "GIẢ LẬP · " + engineId;
        public bool SendsTextOffDevice => false;
        public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
        { Calls++; return Task.FromResult("Xin chào."); }
    }
}
