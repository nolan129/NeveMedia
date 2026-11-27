using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

public sealed class GeminiTranslator(HttpClient httpClient, ITranslationKeyStore keyStore,
    ITranslationUsageMeter usageMeter, Uri? baseUrl = null) : ITextTranslator
{
    private readonly CloudTranslationClient client = new(httpClient, keyStore, usageMeter);
    private readonly Uri endpoint = CloudTranslationClient.Endpoint(baseUrl, "https://generativelanguage.googleapis.com/",
        "v1beta/models/gemini-3.5-flash-lite:generateContent");
    public string EngineId => TranslationEngines.Gemini;
    public string DisplayName => "Gemini 3.5 Flash-Lite";
    public bool SendsTextOffDevice => true;

    public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage,
        IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
    {
        CloudTranslationClient.ValidateInput(text, sourceLanguage, targetLanguage);
        string language = sourceLanguage switch { "en" => "English", "zh" or "zh-CN" => "Chinese", _ => sourceLanguage };
        string prompt = $"You are a professional subtitle translator. Translate the user's {language} text into natural, concise spoken Vietnamese. Keep names and numbers. Output ONLY the Vietnamese translation, nothing else.";
        string[] context = previousSourceLines.TakeLast(2).ToArray();
        string user = context.Length == 0 ? text : "Context lines (do NOT translate, only for reference):\n" + string.Join("\n", context) + "\n\n" + text;
        return client.TranslateAsync(EngineId, endpoint, new
        {
            systemInstruction = new { parts = new[] { new { text = prompt } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = user } } } },
            generationConfig = new { temperature = 0 }
        }, text, checked(CloudTranslationClient.Characters(text) + context.Sum(CloudTranslationClient.Characters)), ReadText, cancellationToken);
    }

    private static string ReadText(JsonElement root)
    {
        var candidate = root.GetProperty("candidates")[0];
        if (candidate.TryGetProperty("finishReason", out var reason) && reason.GetString() != "STOP")
            throw new TranslationException("BadResponse", "Dịch vụ dịch chưa trả bản dịch hoàn chỉnh; đã giữ câu gốc.");
        var parts = candidate.GetProperty("content").GetProperty("parts").EnumerateArray();
        return string.Concat(parts.Where(p => !p.TryGetProperty("thought", out var thought) || !thought.GetBoolean())
            .Select(p => p.GetProperty("text").GetString() ?? ""));
    }
}
