using NeveMedia.Application.Ai;

namespace NeveMedia.Windows.Tests.Capture;

public sealed class CaptureLocalTranslationTests
{
    [Theory]
    [InlineData(TranslationEngines.Nllb, false)] [InlineData(TranslationEngines.Qwen, true)]
    [InlineData(TranslationEngines.GoogleNmt, false)] [InlineData(TranslationEngines.Gemini, false)]
    public async Task Local_selection_or_missing_key_never_calls_cloud(string engine, bool key)
    {
        var local = new Local(); var cloud = new Cloud(engine); var keys = new Keys(key);
        var service = Service(engine, local, cloud, keys);
        var result = await (Task<string>)CaptureCode.Invoke(service, "TranslateAsync", "hello", "en", "vi", CancellationToken.None)!;
        Assert.Equal("local result", result); Assert.Equal(1, local.Calls); Assert.Equal(0, cloud.Calls);
        Assert.Equal(new[] { "hello" }, local.Texts); Assert.Equal("en", local.Source); Assert.Equal("vi", local.Target);
        Assert.Equal(TranslationEngines.IsCloud(engine) ? 1 : 0, keys.Checks);
    }

    [Theory]
    [InlineData(TranslationEngines.GoogleNmt)] [InlineData(TranslationEngines.Gemini)]
    public async Task Saved_key_preserves_cloud_and_does_not_start_local(string engine)
    {
        var local = new Local(); var cloud = new Cloud(engine);
        var service = Service(engine, local, cloud, new Keys(true));
        Assert.Equal("cloud result", await (Task<string>)CaptureCode.Invoke(service, "TranslateAsync", "hello", "en", "vi", CancellationToken.None)!);
        Assert.Equal(1, cloud.Calls); Assert.Equal(0, local.Calls);
    }

    [Theory]
    [InlineData("NoKey", true)] [InlineData("InvalidKey", false)] [InlineData("Network", false)]
    public async Task Only_missing_key_falls_back(string code, bool fallback)
    {
        var local = new Local(); var cloud = new Cloud(TranslationEngines.GoogleNmt) { Error = new TranslationException(code, code) };
        var service = Service(cloud.EngineId, local, cloud, new Keys(true));
        var task = (Task<string>)CaptureCode.Invoke(service, "TranslateAsync", "hello", "en", "vi", CancellationToken.None)!;
        if (fallback) Assert.Equal("local result", await task);
        else Assert.Equal(code, (await Assert.ThrowsAsync<TranslationException>(() => task)).Code);
        Assert.Equal(fallback ? 1 : 0, local.Calls);
    }

    [Fact]
    public async Task Closing_local_request_propagates_cancellation()
    {
        var local = new Local { Wait = true };
        var service = Service(TranslationEngines.Nllb, local, new Cloud(TranslationEngines.GoogleNmt), new Keys(false));
        using var cancel = new CancellationTokenSource();
        var task = (Task<string>)CaptureCode.Invoke(service, "TranslateAsync", "xin chào", "vi", "en", cancel.Token)!;
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(local.Token.IsCancellationRequested);
    }

    private static object Service(string engine, Local local, Cloud cloud, Keys keys)
    {
        var service = CaptureCode.New("CaptureTranslationService", (Func<string>)(() => engine), new ITextTranslator[] { cloud });
        service.GetType().GetProperty("Keys")!.SetValue(service, keys);
        service.GetType().GetProperty("Local")!.SetValue(service, local);
        return service;
    }
    private sealed class Local : ITextTranslationService
    {
        public int Calls; public bool Wait;
        public IReadOnlyList<string>? Texts; public string? Source, Target; public CancellationToken Token;
        public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLanguage, string targetLanguage, CancellationToken cancellationToken = default)
        {
            Calls++; Texts = texts; Source = sourceLanguage; Target = targetLanguage; Token = cancellationToken;
            if (Wait) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new[] { "local result" };
        }
    }
    private sealed class Cloud(string engine) : ITextTranslator
    {
        public string EngineId => engine; public string DisplayName => engine; public bool SendsTextOffDevice => true;
        public int Calls; public Exception? Error;
        public Task<string> TranslateAsync(string text, string sourceLanguage, string targetLanguage, IReadOnlyList<string> previousSourceLines, CancellationToken cancellationToken = default)
        { Calls++; return Error is null ? Task.FromResult("cloud result") : Task.FromException<string>(Error); }
    }
    private sealed class Keys(bool key) : ITranslationKeyStore
    {
        public int Checks;
        public Task<bool> HasKeyAsync(string engineId, CancellationToken cancellationToken = default) { Checks++; return Task.FromResult(key); }
        public Task<string?> GetKeyAsync(string engineId, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task SetKeyAsync(string engineId, string apiKey, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task ClearKeyAsync(string engineId, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }
}
