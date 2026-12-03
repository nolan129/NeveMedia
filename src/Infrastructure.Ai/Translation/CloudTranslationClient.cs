using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>Text-only HTTP transport. Provider bodies and transport exceptions must never escape to callers.</summary>
internal sealed class CloudTranslationClient(HttpClient http, ITranslationKeyStore keys, ITranslationUsageMeter meter)
{
    public async Task<string> TranslateAsync(string engine, Uri endpoint, object body, string sourceText, int characters,
        Func<JsonElement, string> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? key = await keys.GetKeyAsync(engine, ct);
        if (string.IsNullOrWhiteSpace(key)) throw new TranslationException("NoKey", "Chưa lưu API key cho engine dịch đã chọn.");
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
                request.Headers.Add("X-Goog-Api-Key", key);
                using var response = await http.SendAsync(request, timeout.Token);
                string json = await response.Content.ReadAsStringAsync(timeout.Token);
                if (!response.IsSuccessStatusCode)
                {
                    if ((int)response.StatusCode >= 500) throw NetworkError();
                    throw MapError(response.StatusCode, json);
                }
                string translation;
                try
                {
                    using var document = JsonDocument.Parse(json);
                    translation = ValidateTranslation(sourceText, read(document.RootElement));
                }
                catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
                { throw BadResponse(); }
                await meter.AddAsync(engine, characters, ct);
                return translation;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (attempt != 0) throw NetworkError();
            }
            catch (HttpRequestException)
            {
                if (attempt != 0) throw NetworkError();
            }
            catch (TranslationException e) when (e.Code == "Network" && attempt == 0) { }
            await Task.Delay(TimeSpan.FromMilliseconds(300), ct);
        }
    }

    public static void ValidateInput(string text, string source, string target, string allowedTarget = "vi")
    {
        if (target != allowedTarget || string.IsNullOrWhiteSpace(source) || source.Length > 12 ||
            !source.All(c => char.IsAsciiLetter(c) || c == '-'))
            throw new TranslationException("UnsupportedLanguage", allowedTarget == "vi" ? "Engine dịch chỉ hỗ trợ ngôn ngữ đích tiếng Việt (vi)." : "Ngôn ngữ đích không được hỗ trợ.");
        if (string.IsNullOrWhiteSpace(text)) throw BadResponse();
    }

    public static Uri Endpoint(Uri? baseUrl, string defaultBase, string path)
    {
        var root = baseUrl ?? new Uri(defaultBase);
        if (!root.IsAbsoluteUri || root.Scheme is not ("https" or "http") || root.Query.Length != 0 || root.UserInfo.Length != 0 || root.Fragment.Length != 0)
            throw new ArgumentException("Địa chỉ dịch không hợp lệ.", nameof(baseUrl));
        return new Uri(root, path);
    }

    public static int Characters(string text) => text.EnumerateRunes().Count();

    private static string ValidateTranslation(string source, string translated)
    {
        if (string.IsNullOrWhiteSpace(translated)) throw BadResponse();
        // Same multiset and name checks as the worker's validate_translation.
        static string[] Numbers(string text) => Regex.Matches(text, @"\d+(?:[.,:/-]\d+)*")
            .Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
        if (!Numbers(source).SequenceEqual(Numbers(translated)))
            throw new TranslationException("BadResponse", "Bản dịch đổi số; đã giữ câu gốc để kiểm tra.");
        var names = Regex.Matches(source, @"\b(?:[A-Z][a-z]+(?:[A-Z][A-Za-z]*)+|[A-Z]{2,}|[A-Z][a-z]+(?: [A-Z][a-z]+)+)\b");
        if (names.Any(name => !translated.Contains(name.Value, StringComparison.Ordinal)))
            throw new TranslationException("BadResponse", "Bản dịch đổi tên riêng; đã giữ câu gốc để kiểm tra.");
        return translated.Trim();
    }

    private static TranslationException MapError(HttpStatusCode status, string body)
    {
        // Inspect for classification only. Never include the body (which may echo a key or cue) in an exception.
        string error = "";
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var value)) error = value.GetRawText().ToLowerInvariant();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        if (error.Contains("ratelimit") || error.Contains("rate limit") || error.Contains("per minute"))
            return new("RateLimited", "Dịch cloud đang bị giới hạn tốc độ; hãy thử lại sau.");
        if (error.Contains("quota") || error.Contains("dailylimit") || error.Contains("daily limit"))
            return new("QuotaExceeded", "Đã hết hạn mức dịch cloud; hãy kiểm tra hạn mức của tài khoản.");
        return status switch
        {
            HttpStatusCode.TooManyRequests => new("RateLimited", "Dịch cloud đang bị giới hạn tốc độ; hãy thử lại sau."),
            HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                new("InvalidKey", "API key không hợp lệ hoặc chưa được cấp quyền dùng dịch vụ dịch."),
            _ => BadResponse()
        };
    }

    private static TranslationException NetworkError() => new("Network", "Không kết nối được dịch vụ dịch hoặc yêu cầu đã quá 10 giây.");
    private static TranslationException BadResponse() => new("BadResponse", "Dịch vụ dịch trả dữ liệu không hợp lệ; đã giữ câu gốc.");
}
