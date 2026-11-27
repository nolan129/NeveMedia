using System.Net;
using System.Text;
using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public class TranslationCloudTests
{
    private const string Key = "test-key-for-translation-123456789";
    private sealed class Keys : ITranslationKeyStore
    {
        public string? KeyValue = Key;
        public Task<bool> HasKeyAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(KeyValue is not null);
        public Task<string?> GetKeyAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(KeyValue);
        public Task SetKeyAsync(string engineId, string apiKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ClearKeyAsync(string engineId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Meter : ITranslationUsageMeter
    {
        public List<(string Engine, int Characters)> Added = [];
        public Task AddAsync(string engineId, int characters, CancellationToken cancellationToken = default)
        { Added.Add((engineId, characters)); return Task.CompletedTask; }
        public Task<TranslationUsage> GetAsync(string engineId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { Calls++; return handle(request, cancellationToken); }
    }
    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Success(bool gemini, string text = "xin chào 2026") => Json(gemini
        ? JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text } } }, finishReason = "STOP" } } })
        : JsonSerializer.Serialize(new { data = new { translations = new[] { new { translatedText = text } } } }));
    private static ITextTranslator Translator(bool gemini, HttpClient http, Keys keys, Meter meter, Uri? baseUrl = null) =>
        gemini ? new GeminiTranslator(http, keys, meter, baseUrl) : new GoogleNmtTranslator(http, keys, meter, baseUrl);

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Request_uses_text_only_json_key_header_and_expected_endpoint(bool gemini)
    {
        var keys = new Keys(); var meter = new Meter();
        using var handler = new Handler(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(gemini ? "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent"
                : "https://translation.googleapis.com/language/translate/v2", request.RequestUri!.AbsoluteUri);
            Assert.Equal(Key, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            Assert.DoesNotContain(Key, request.RequestUri.AbsoluteUri); Assert.Equal("", request.RequestUri.Query);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            string body = await request.Content.ReadAsStringAsync(ct);
            Assert.DoesNotContain(Key, body);
            using var document = JsonDocument.Parse(body); var root = document.RootElement;
            if (gemini)
            {
                Assert.Equal(3, root.EnumerateObject().Count());
                Assert.Equal("You are a professional subtitle translator. Translate the user's Chinese text into natural, concise spoken Vietnamese. Keep names and numbers. Output ONLY the Vietnamese translation, nothing else.",
                    root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
                Assert.Equal("Context lines (do NOT translate, only for reference):\n上一句\n再一句\n\n你好 2026",
                    root.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());
                Assert.Equal("user", root.GetProperty("contents")[0].GetProperty("role").GetString());
                Assert.Equal(0, root.GetProperty("generationConfig").GetProperty("temperature").GetInt32());
                Assert.False(root.GetProperty("generationConfig").TryGetProperty("thinkingBudget", out _));
            }
            else
            {
                Assert.Equal(4, root.EnumerateObject().Count());
                Assert.Equal("你好 2026", root.GetProperty("q").GetString()); Assert.Equal("zh-CN", root.GetProperty("source").GetString());
                Assert.Equal("vi", root.GetProperty("target").GetString()); Assert.Equal("text", root.GetProperty("format").GetString());
            }
            return Success(gemini);
        });
        using var http = new HttpClient(handler);
        var translator = Translator(gemini, http, keys, meter);
        Assert.True(translator.SendsTextOffDevice); Assert.False(string.IsNullOrWhiteSpace(translator.DisplayName));
        Assert.Equal(gemini ? TranslationEngines.Gemini : TranslationEngines.GoogleNmt, translator.EngineId);
        Assert.Equal("xin chào 2026", await translator.TranslateAsync("你好 2026", "zh", "vi", ["ignored", "上一句", "再一句"]));
        Assert.Equal((translator.EngineId, gemini ? 13 : 7), Assert.Single(meter.Added));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Base_url_is_injectable_and_english_language_is_unchanged(bool gemini)
    {
        using var handler = new Handler(async (r, ct) =>
        {
            Assert.Equal("translation.test", r.RequestUri!.Host);
            using var json = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
            if (gemini)
            {
                Assert.Contains("English text", json.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
                Assert.Equal("hello 2026", json.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());
            }
            else Assert.Equal("en", json.RootElement.GetProperty("source").GetString());
            return Success(gemini);
        });
        using var http = new HttpClient(handler);
        await Translator(gemini, http, new(), new(), new("https://translation.test/")).TranslateAsync("hello 2026", "en", "vi", []);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Missing_key_never_sends_or_meters(bool gemini)
    {
        using var handler = new Handler((_, _) => throw new InvalidOperationException("No request expected"));
        using var http = new HttpClient(handler); var meter = new Meter();
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new() { KeyValue = null }, meter)
            .TranslateAsync("hello", "en", "vi", []));
        Assert.Equal("NoKey", error.Code); Assert.Contains("Chưa lưu", error.Message); Assert.Equal(0, handler.Calls); Assert.Empty(meter.Added);
    }

    [Theory]
    [InlineData(false, 400, "bad key", "InvalidKey")] [InlineData(true, 400, "bad key", "InvalidKey")]
    [InlineData(false, 403, "forbidden", "InvalidKey")] [InlineData(true, 403, "forbidden", "InvalidKey")]
    [InlineData(false, 429, "too many requests", "RateLimited")] [InlineData(true, 429, "too many requests", "RateLimited")]
    [InlineData(false, 403, "dailyLimitExceeded", "QuotaExceeded")] [InlineData(true, 429, "quota exceeded", "QuotaExceeded")]
    [InlineData(false, 403, "userRateLimitExceeded", "RateLimited")] [InlineData(true, 429, "quota per minute", "RateLimited")]
    [InlineData(false, 404, "unknown", "BadResponse")] [InlineData(true, 404, "unknown", "BadResponse")]
    public async Task Http_errors_are_classified_without_echoing_response_or_key(bool gemini, int status, string reason, string code)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(JsonSerializer.Serialize(new
        { error = new { message = reason + " " + Key + " private cue text" } }), (HttpStatusCode)status)));
        using var http = new HttpClient(handler); var meter = new Meter();
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new(), meter).TranslateAsync("hello", "en", "vi", []));
        Assert.Equal(code, error.Code); Assert.DoesNotContain(Key, error.ToString()); Assert.DoesNotContain("private cue text", error.ToString());
        Assert.Null(error.InnerException); Assert.Equal(1, handler.Calls); Assert.Empty(meter.Added);
    }

    [Theory] [InlineData(false, 500)] [InlineData(true, 503)] [InlineData(false, 502)] [InlineData(true, 500)]
    public async Task Server_failure_retries_once_then_succeeds_and_counts_once(bool gemini, int status)
    {
        int attempt = 0;
        using var handler = new Handler((_, _) => Task.FromResult(++attempt == 1 ? Json("{}", (HttpStatusCode)status) : Success(gemini)));
        using var http = new HttpClient(handler); var meter = new Meter();
        Assert.Equal("xin chào 2026", await Translator(gemini, http, new(), meter).TranslateAsync("hello 2026", "en", "vi", []));
        Assert.Equal(2, handler.Calls); Assert.Equal(10, Assert.Single(meter.Added).Characters);
    }

    [Theory] [InlineData(false, false)] [InlineData(true, false)] [InlineData(false, true)] [InlineData(true, true)]
    public async Task Network_and_timeout_failures_retry_once_with_safe_errors(bool gemini, bool timeout)
    {
        using var handler = new Handler((_, ct) =>
        {
            Assert.True(ct.CanBeCanceled);
            if (timeout) throw new OperationCanceledException(Key + " private cue text");
            throw new HttpRequestException(Key + " private cue text");
        });
        using var http = new HttpClient(handler); var meter = new Meter();
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new(), meter).TranslateAsync("hello", "en", "vi", []));
        Assert.Equal("Network", error.Code); Assert.Equal(2, handler.Calls); Assert.Empty(meter.Added);
        Assert.DoesNotContain(Key, error.ToString()); Assert.DoesNotContain("private cue text", error.ToString());
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Persistent_server_failure_stops_after_two_requests(bool gemini)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json("{}", HttpStatusCode.ServiceUnavailable)));
        using var http = new HttpClient(handler); var meter = new Meter();
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new(), meter).TranslateAsync("hello", "en", "vi", []));
        Assert.Equal("Network", error.Code); Assert.Equal(2, handler.Calls); Assert.Empty(meter.Added);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Caller_cancellation_propagates_without_retry(bool gemini)
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new Handler((_, ct) => { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); throw new InvalidOperationException(); });
        using var http = new HttpClient(handler); var meter = new Meter();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Translator(gemini, http, new(), meter)
            .TranslateAsync("hello", "en", "vi", [], cancellation.Token));
        Assert.Equal(1, handler.Calls); Assert.Empty(meter.Added);
    }

    [Theory]
    [InlineData(false, "{}")] [InlineData(true, "{}")]
    [InlineData(false, "not json")] [InlineData(true, "not json")]
    [InlineData(false, "{\"data\":{\"translations\":[]}}")]
    [InlineData(true, "{\"candidates\":[]}")]
    [InlineData(false, "{\"data\":{\"translations\":[{\"translatedText\":4}]}}")]
    [InlineData(true, "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":4}]}}]}")]
    public async Task Malformed_response_is_rejected_without_retry_or_metering(bool gemini, string body)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json(body))); using var http = new HttpClient(handler); var meter = new Meter();
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new(), meter).TranslateAsync("hello", "en", "vi", []));
        Assert.Equal("BadResponse", error.Code); Assert.Equal(1, handler.Calls); Assert.Empty(meter.Added);
    }

    [Theory]
    [InlineData(false, "giá 2027")] [InlineData(true, "giá 2027")]
    [InlineData(false, "giá 2026 2026")] [InlineData(true, "giá 2026 2026")]
    [InlineData(false, "giá")] [InlineData(true, "giá")]
    public async Task Changed_added_or_missing_numbers_are_rejected(bool gemini, string translated)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Success(gemini, translated))); using var http = new HttpClient(handler); var meter = new Meter();
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new(), meter).TranslateAsync("price 2026", "en", "vi", []));
        Assert.Equal("BadResponse", error.Code); Assert.StartsWith("Bản dịch đổi số", error.Message); Assert.Empty(meter.Added);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Worker_name_guard_is_also_applied(bool gemini)
    {
        using var handler = new Handler((_, _) => Task.FromResult(Success(gemini, "xin chào"))); using var http = new HttpClient(handler); var meter = new Meter();
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new(), meter).TranslateAsync("hello NeveMedia", "en", "vi", []));
        Assert.Equal("BadResponse", error.Code); Assert.Contains("tên riêng", error.Message); Assert.Empty(meter.Added);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Unsupported_target_is_rejected_before_http(bool gemini)
    {
        using var handler = new Handler((_, _) => throw new InvalidOperationException()); using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<TranslationException>(() => Translator(gemini, http, new(), new()).TranslateAsync("hello", "en", "fr", []));
        Assert.Equal("UnsupportedLanguage", error.Code); Assert.Equal(0, handler.Calls);
    }

    [Fact] public async Task Google_unescapes_html_entities_before_validation()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Success(false, "Tom &amp; Jerry &#50;&#48;&#50;&#54; &#39;xin chào&#39;")));
        using var http = new HttpClient(handler); var meter = new Meter();
        Assert.Equal("Tom & Jerry 2026 'xin chào'", await new GoogleNmtTranslator(http, new Keys(), meter).TranslateAsync("Tom & Jerry 2026", "en", "vi", []));
        Assert.Single(meter.Added);
    }

    [Fact] public async Task Gemini_concatenates_text_parts_without_thoughts()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"private thought\",\"thought\":true},{\"text\":\"xin chào \"},{\"text\":\"2026\"}]},\"finishReason\":\"STOP\"}]}")));
        using var http = new HttpClient(handler);
        Assert.Equal("xin chào 2026", await new GeminiTranslator(http, new Keys(), new Meter()).TranslateAsync("hello 2026", "en", "vi", []));
    }

    [Fact] public async Task Gemini_truncated_output_is_rejected()
    {
        using var handler = new Handler((_, _) => Task.FromResult(Json("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"xin chào\"}]},\"finishReason\":\"MAX_TOKENS\"}]}")));
        using var http = new HttpClient(handler); var meter = new Meter();
        Assert.Equal("BadResponse", (await Assert.ThrowsAsync<TranslationException>(() => new GeminiTranslator(http, new Keys(), meter)
            .TranslateAsync("hello", "en", "vi", []))).Code); Assert.Empty(meter.Added);
    }
}
