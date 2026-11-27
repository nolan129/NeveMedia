using System.Net;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

public sealed class GoogleNmtTranslator(HttpClient httpClient, ITranslationKeyStore keyStore,
    ITranslationUsageMeter usageMeter, Uri? baseUrl = null) : ITextTranslator
{
    private readonly CloudTranslationClient client = new(httpClient, keyStore, usageMeter);
    private readonly Uri endpoint = CloudTranslationClient.Endpoint(baseUrl, "https://translation.googleapis.com/", "language/translate/v2");
    public string EngineId => TranslationEngines.GoogleNmt;
    public string DisplayName => "Google Translate NMT";
    public bool SendsTextOffDevice => true;

    public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage,
        IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
    {
        CloudTranslationClient.ValidateInput(text, sourceLanguage, targetLanguage);
        return client.TranslateAsync(EngineId, endpoint,
            new { q = text, source = sourceLanguage == "zh" ? "zh-CN" : sourceLanguage, target = targetLanguage, format = "text" },
            text, CloudTranslationClient.Characters(text),
            root => WebUtility.HtmlDecode(root.GetProperty("data").GetProperty("translations")[0].GetProperty("translatedText").GetString() ?? ""),
            cancellationToken);
    }
}
