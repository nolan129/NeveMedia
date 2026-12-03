using System.Net;
using System.Text.RegularExpressions;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

public sealed class GoogleNmtTranslator(HttpClient httpClient, ITranslationKeyStore keyStore,
    ITranslationUsageMeter usageMeter, Uri? baseUrl = null, IGlossaryStore? glossaryStore = null, string translationTarget = "vi") : ITextTranslator
{
    private readonly CloudTranslationClient client = new(httpClient, keyStore, usageMeter);
    private readonly Uri endpoint = CloudTranslationClient.Endpoint(baseUrl, "https://translation.googleapis.com/", "language/translate/v2");
    public string EngineId => TranslationEngines.GoogleNmt;
    public string DisplayName => "Google Translate NMT";
    public bool SendsTextOffDevice => true;

    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage,
        IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
    {
        CloudTranslationClient.ValidateInput(text, sourceLanguage, targetLanguage, translationTarget);
        var document = glossaryStore is null ? GlossaryDocument.Empty : await glossaryStore.LoadAsync(cancellationToken);
        if (document.Enabled && document.Entries.Count > 0) text = text.Normalize();
        var found = document.Enabled ? Glossary.Match(text, document.Entries, sourceLanguage, targetLanguage) : [];
        string query = text;
        if (found.Count > 0)
        {
            // Encode the source too: user text can contain literal HTML markup.
            var html = new System.Text.StringBuilder();
            int end = 0;
            foreach (var match in found)
            {
                html.Append(WebUtility.HtmlEncode(text[end..match.Start]));
                html.Append("<span translate=\"no\" class=\"notranslate\">").Append(WebUtility.HtmlEncode(match.Entry.Target)).Append("</span>");
                end = match.Start + match.Length;
            }
            query = html.Append(WebUtility.HtmlEncode(text[end..])).ToString();
        }
        string validationSource = Glossary.Replace(text, found, e => e.Target);
        return await client.TranslateAsync(EngineId, endpoint,
            new { q = query, source = sourceLanguage == "zh" ? "zh-CN" : sourceLanguage, target = targetLanguage, format = found.Count > 0 ? "html" : "text" },
            validationSource, CloudTranslationClient.Characters(query),
            root =>
            {
                string value = root.GetProperty("data").GetProperty("translations")[0].GetProperty("translatedText").GetString() ?? "";
                if (found.Count > 0) value = Regex.Replace(value, "<[^>]+>", "");
                value = WebUtility.HtmlDecode(value);
                CloudGlossary.RequireTargets(value, found);
                return value;
            },
            cancellationToken);
    }
}
