using System.Net;
using System.Net.Http;
using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class CaptureEnglishTranslationTests
{
    [Theory]
    [InlineData(TranslationEngines.GoogleNmt)] [InlineData(TranslationEngines.Gemini)]
    public async Task Vietnamese_to_english_uses_same_provider_key_and_meter_with_no_images(string engine)
    {
        var handler = new Transport(engine); using var http = new HttpClient(handler); var meter = new Meter();
        var translator = (ITextTranslator)CaptureCode.New("CaptureEnglishTranslator", engine, http, new Keys(), meter);
        Assert.Equal("Hello 42", await translator.TranslateAsync("Xin chào 42", "vi", "en", []));
        Assert.Equal("test-key", handler.Key); Assert.DoesNotContain("test-key", handler.Uri!.AbsoluteUri);
        Assert.Equal(engine, meter.Engine); Assert.Equal(11, meter.Characters);
        Assert.DoesNotContain("image", handler.Body!.Value.GetRawText(), StringComparison.OrdinalIgnoreCase);
        if (engine == TranslationEngines.GoogleNmt)
        {
            Assert.Equal("translation.googleapis.com", handler.Uri.Host);
            Assert.Equal("en", handler.Body.Value.GetProperty("target").GetString());
            Assert.Equal("vi", handler.Body.Value.GetProperty("source").GetString());
            Assert.Equal("Xin chào 42", handler.Body.Value.GetProperty("q").GetString());
        }
        else
        {
            Assert.Equal("generativelanguage.googleapis.com", handler.Uri.Host);
            Assert.Contains("English", handler.Body.Value.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
            Assert.Equal("Xin chào 42", handler.Body.Value.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());
        }
    }
    [Fact] public async Task Missing_key_never_sends_request()
    {
        var handler = new Transport(TranslationEngines.GoogleNmt); using var http = new HttpClient(handler);
        var translator = (ITextTranslator)CaptureCode.New("CaptureEnglishTranslator", TranslationEngines.GoogleNmt, http, new Keys { Key = null }, new Meter());
        var error = await Assert.ThrowsAsync<TranslationException>(() => translator.TranslateAsync("Xin chào", "vi", "en", []));
        Assert.Equal("NoKey", error.Code); Assert.Equal(0, handler.Calls);
    }
    [Theory] [InlineData(403, "InvalidKey")] [InlineData(429, "RateLimited")] [InlineData(500, "Network")]
    public async Task Provider_errors_are_sanitized_and_not_counted(int status, string code)
    {
        var handler = new Transport(TranslationEngines.GoogleNmt) { Status = (HttpStatusCode)status }; using var http = new HttpClient(handler); var meter = new Meter();
        var translator = (ITextTranslator)CaptureCode.New("CaptureEnglishTranslator", TranslationEngines.GoogleNmt, http, new Keys(), meter);
        var error = await Assert.ThrowsAsync<TranslationException>(() => translator.TranslateAsync("Xin chào", "vi", "en", []));
        Assert.Equal(code, error.Code); Assert.DoesNotContain("test-key", error.Message); Assert.Equal(0, meter.Characters);
        Assert.Equal(status == 500 ? 2 : 1, handler.Calls);
    }
    [Fact] public async Task Cancellation_is_forwarded_to_http()
    {
        var handler = new Transport(TranslationEngines.GoogleNmt) { Wait = true }; using var http = new HttpClient(handler);
        var translator = (ITextTranslator)CaptureCode.New("CaptureEnglishTranslator", TranslationEngines.GoogleNmt, http, new Keys(), new Meter());
        using var cancel = new CancellationTokenSource();
        var task = translator.TranslateAsync("Xin chào", "vi", "en", [], cancel.Token);
        await handler.Started.Task; cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task); Assert.True(handler.Token.IsCancellationRequested);
    }
    private sealed class Transport(string engine) : HttpMessageHandler
    {
        public int Calls; public string? Key; public Uri? Uri; public JsonElement? Body; public HttpStatusCode Status = HttpStatusCode.OK; public bool Wait; public CancellationToken Token;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++; Uri = request.RequestUri; Key = request.Headers.GetValues("X-Goog-Api-Key").Single(); Token = cancellationToken;
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)); Body = document.RootElement.Clone(); Started.TrySetResult();
            if (Wait) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            string result = engine == TranslationEngines.GoogleNmt ? "{\"data\":{\"translations\":[{\"translatedText\":\"Hello 42\"}]}}"
                : "{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"parts\":[{\"text\":\"Hello 42\"}]}}]}";
            return new(Status) { Content = new StringContent(Status == HttpStatusCode.OK ? result : "test-key must not leak") };
        }
    }
    private sealed class Keys : ITranslationKeyStore
    {
        public string? Key = "test-key";
        public Task<bool> HasKeyAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(Key is not null);
        public Task<string?> GetKeyAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(Key);
        public Task SetKeyAsync(string engineId, string apiKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearKeyAsync(string engineId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class Meter : ITranslationUsageMeter
    {
        public string? Engine; public int Characters;
        public Task<TranslationUsage> GetAsync(string engineId, CancellationToken cancellationToken = default) => Task.FromResult(new TranslationUsage(engineId, Characters, 500000));
        public Task AddAsync(string engineId, int characters, CancellationToken cancellationToken = default) { Engine = engineId; Characters += characters; return Task.CompletedTask; }
    }
}
