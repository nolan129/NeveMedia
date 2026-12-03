using System.Net;
using System.Text;
using System.Text.Json;
using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public sealed class GlossaryTranslationTests
{
    private sealed class Store(GlossaryDocument document) : IGlossaryStore
    {
        public Task<GlossaryDocument> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(document);
        public Task SaveAsync(GlossaryDocument value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Keys : ITranslationKeyStore
    {
        public Task<string?> GetKeyAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<string?>("fake-key");
        public Task<bool> HasKeyAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task SetKeyAsync(string id, string value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ClearKeyAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Meter : ITranslationUsageMeter
    {
        public Task AddAsync(string id, int characters, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TranslationUsage> GetAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
    private sealed class Handler(Func<JsonElement, string> read, bool gemini) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            string value = read(doc.RootElement);
            object response = gemini ? new { candidates = new[] { new { content = new { parts = new[] { new { text = value } } }, finishReason = "STOP" } } }
                : new { data = new { translations = new[] { new { translatedText = value } } } };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json") };
        }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Cloud_sends_only_matching_terms_preserves_overridden_names_and_one_request(bool gemini)
    {
        var store = new Store(new(true, [new("OpenAI", "Trí tuệ mở"), new("SECRET", "never send this") ]));
        using var handler = new Handler(root =>
        {
            Assert.DoesNotContain("SECRET", root.ToString()); Assert.DoesNotContain("never send this", root.ToString());
            if (gemini)
            {
                var prompt = root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString()!;
                Assert.Contains("Mandatory glossary", prompt); Assert.Contains("OpenAI", prompt);
                Assert.Equal("Open OpenAI", root.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());
                return "Mở Trí tuệ mở";
            }
            Assert.Equal("html", root.GetProperty("format").GetString());
            string query = root.GetProperty("q").GetString()!;
            Assert.Contains("translate=\"no\"", query); Assert.DoesNotContain("OpenAI", query);
            return query;
        }, gemini);
        using var http = new HttpClient(handler);
        ITextTranslator translator = gemini ? new GeminiTranslator(http, new Keys(), new Meter(), glossaryStore: store)
            : new GoogleNmtTranslator(http, new Keys(), new Meter(), glossaryStore: store);
        Assert.Contains("Trí tuệ mở", await translator.TranslateAsync("Open OpenAI", "en", "vi", []));
        Assert.Equal(1, handler.Calls);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Disabled_or_nonmatching_glossary_keeps_plain_requests(bool gemini)
    {
        foreach (bool enabled in new[] { false, true })
        {
            using var handler = new Handler(root =>
            {
                if (gemini) Assert.DoesNotContain("glossary", root.ToString());
                else Assert.Equal("text", root.GetProperty("format").GetString());
                return "xin chào";
            }, gemini);
            using var http = new HttpClient(handler);
            var store = new Store(new(enabled, [new("SECRET", "private")]));
            ITextTranslator translator = gemini ? new GeminiTranslator(http, new Keys(), new Meter(), glossaryStore: store)
                : new GoogleNmtTranslator(http, new Keys(), new Meter(), glossaryStore: store);
            Assert.Equal("xin chào", await translator.TranslateAsync("hello", "en", "vi", []));
        }
    }
    [Fact] public async Task Google_HTML_encodes_literal_markup_and_target_and_supports_capture_reverse_pair()
    {
        using var handler = new Handler(root =>
        {
            Assert.Equal("en", root.GetProperty("target").GetString());
            string q = root.GetProperty("q").GetString()!;
            Assert.Contains("&lt;b&gt;", q); Assert.Contains("&lt;Aurora&gt;", q);
            return q;
        }, false);
        using var http = new HttpClient(handler);
        var store = new Store(new(true, [new("Cực Quang", "<Aurora>", "vi", "en")]));
        var translator = new GoogleNmtTranslator(http, new Keys(), new Meter(), glossaryStore: store, translationTarget: "en");
        Assert.Equal("<b> <Aurora>", await translator.TranslateAsync("<b> Cực Quang", "vi", "en", []));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Cloud_missing_target_fails_safely_without_another_call(bool gemini)
    {
        using var handler = new Handler(_ => "câu đã bị đổi thuật ngữ", gemini);
        using var http = new HttpClient(handler);
        var store = new Store(new(true, [new("Aurora", "Cực Quang")]));
        ITextTranslator translator = gemini ? new GeminiTranslator(http, new Keys(), new Meter(), glossaryStore: store)
            : new GoogleNmtTranslator(http, new Keys(), new Meter(), glossaryStore: store);
        var error = await Assert.ThrowsAsync<TranslationException>(() => translator.TranslateAsync("Aurora", "en", "vi", []));
        Assert.Equal("GlossaryNotRetained", error.Code); Assert.Equal(1, handler.Calls);
        Assert.DoesNotContain("Aurora", error.Message);
    }
    [Fact] public async Task Maximum_unicode_glossary_uses_bounded_chunks_and_references_snapshot()
    {
        var entries = Enumerable.Range(0, 2000).Select(i => new GlossaryEntry("术语" + i + new string('界', 70), new string('đ', 80))).ToArray();
        var worker = new AiFakeClient();
        worker.Handle = (kind, _, _, _) => Task.FromResult(AiFakeClient.Reply(kind switch
        { "SetGlossary" => "GlossarySet", "LoadTextTranslator" => "ModelsLoaded", _ => "TextTranslated" }, new { translations = new[] { "xin chào" } }));
        await new TextTranslationService(new AiModels(), worker, new Store(new(true, entries))).TranslateAsync(["hello"], "en", "vi");
        var chunks = worker.Commands.Where(c => c.Type == "SetGlossary").ToArray();
        Assert.Equal(2000, chunks.Sum(c => c.Payload.GetProperty("entries").GetArrayLength()));
        Assert.True(chunks[0].Payload.GetProperty("reset").GetBoolean());
        Assert.All(chunks.Skip(1), c => Assert.False(c.Payload.GetProperty("reset").GetBoolean()));
        Assert.All(chunks, c => Assert.True(JsonSerializer.SerializeToUtf8Bytes(c.Payload, AiMessage.Json).Length < 200 * 1024));
        Assert.True(worker.Commands[^1].Payload.GetProperty("glossaryRef").GetBoolean());
    }
}
