using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Desktop.Services.Capture;

/// <summary>The subtitle translators accept only target=vi. This capture-only adapter supplies vi→en with the same provider, key store and meter.</summary>
public sealed class CaptureEnglishTranslator(string engine, HttpClient http, ITranslationKeyStore keys, ITranslationUsageMeter meter) : ITextTranslator
{
    public string EngineId => engine;
    public string DisplayName => engine;
    public bool SendsTextOffDevice => true;
    public async Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken;
        ct.ThrowIfCancellationRequested();
        if (sourceLanguage != "vi" || targetLanguage != "en" || !TranslationEngines.IsCloud(engine))
            throw new TranslationException("UnsupportedLanguage", "Bộ dịch OCR này chỉ nhận chiều tiếng Việt sang tiếng Anh.");
        if (string.IsNullOrWhiteSpace(text)) throw new TranslationException("BadResponse", "Chưa có văn bản để dịch.");
        string? key = await keys.GetKeyAsync(engine, ct);
        if (string.IsNullOrWhiteSpace(key)) throw new TranslationException("NoKey", "Chưa lưu API key cho engine dịch đã chọn.");
        object body;
        Uri endpoint;
        if (engine == TranslationEngines.GoogleNmt)
        {
            endpoint = new("https://translation.googleapis.com/language/translate/v2");
            body = new { q = text, source = "vi", target = "en", format = "text" };
        }
        else
        {
            endpoint = new("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent");
            body = new
            {
                systemInstruction = new { parts = new[] { new { text = "Translate the user's Vietnamese text into natural English. Keep names and numbers. Output ONLY the English translation, nothing else." } } },
                contents = new[] { new { role = "user", parts = new[] { new { text } } } },
                generationConfig = new { temperature = 0 }
            };
        }
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
                request.Headers.Add("X-Goog-Api-Key", key);
                using var response = await http.SendAsync(request, timeout.Token);
                if ((int)response.StatusCode >= 500) throw Network();
                if (!response.IsSuccessStatusCode)
                    throw response.StatusCode switch
                    {
                        HttpStatusCode.TooManyRequests => new TranslationException("RateLimited", "Dịch cloud đang bị giới hạn tốc độ hoặc hết hạn mức; hãy kiểm tra tài khoản."),
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest => new TranslationException("InvalidKey", "API key không hợp lệ, hết hạn mức hoặc chưa được cấp quyền dùng dịch vụ dịch."),
                        _ => BadResponse()
                    };
                string translated;
                try
                {
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                    var root = document.RootElement;
                    if (engine == TranslationEngines.GoogleNmt)
                        translated = WebUtility.HtmlDecode(root.GetProperty("data").GetProperty("translations")[0].GetProperty("translatedText").GetString() ?? "");
                    else
                    {
                        var candidate = root.GetProperty("candidates")[0];
                        if (candidate.TryGetProperty("finishReason", out var reason) && reason.GetString() != "STOP") throw BadResponse();
                        translated = string.Concat(candidate.GetProperty("content").GetProperty("parts").EnumerateArray()
                            .Where(p => !p.TryGetProperty("thought", out var thought) || !thought.GetBoolean()).Select(p => p.GetProperty("text").GetString()));
                    }
                }
                catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { throw BadResponse(); }
                if (string.IsNullOrWhiteSpace(translated)) throw BadResponse();
                await meter.AddAsync(engine, text.EnumerateRunes().Count(), ct);
                return translated.Trim();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { if (attempt != 0) throw Network(); }
            catch (HttpRequestException) { if (attempt != 0) throw Network(); }
            catch (TranslationException e) when (e.Code == "Network" && attempt == 0) { }
            await Task.Delay(300, ct);
        }
    }
    private static TranslationException Network() => new("Network", "Không kết nối được dịch vụ dịch hoặc yêu cầu đã quá 10 giây.");
    private static TranslationException BadResponse() => new("BadResponse", "Dịch vụ dịch trả dữ liệu không hợp lệ; đã giữ câu gốc.");
}
