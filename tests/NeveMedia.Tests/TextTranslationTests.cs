using NeveMedia.Application.Ai;
using NeveMedia.Infrastructure.Ai;

namespace NeveMedia.Tests;

public sealed class TextTranslationTests
{
    [Fact]
    public async Task Loads_only_cpu_nllb_preserves_order_and_releases_gate()
    {
        var worker = new AiFakeClient();
        worker.Handle = (kind, p, _, _) =>
        {
            Assert.Null(worker.Activities.TryEnter(true));
            Assert.Null(worker.Activities.TryEnter(false));
            return Task.FromResult(AiFakeClient.Reply(kind == "LoadTextTranslator" ? "ModelsLoaded" : "TextTranslated",
                new { translations = new[] { "xin chào", "thế giới" } }));
        };
        var result = await new TextTranslationService(new AiModels(), worker).TranslateAsync(["hello", "world"], "en", "vi");
        Assert.Equal(new[] { "xin chào", "thế giới" }, result);
        Assert.Equal(new[] { "LoadTextTranslator", "TranslateText" }, worker.Commands.Select(c => c.Type));
        var model = worker.Commands[0].Payload.GetProperty("translator");
        Assert.Equal(ModelManifest.Translator, model.GetProperty("id").GetString());
        Assert.Equal("cpu", model.GetProperty("device").GetString());
        Assert.False(worker.Commands[0].Payload.TryGetProperty("asr", out _));
        Assert.Equal("hello", worker.Commands[1].Payload.GetProperty("texts")[0].GetString());
        Assert.False(worker.Activities.IsBusy);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Busy_live_or_file_fails_before_model_probe(bool live)
    {
        var worker = new AiFakeClient();
        using var held = worker.Activities.TryEnter(live);
        var error = await Assert.ThrowsAsync<AiWorkerException>(() => new TextTranslationService(new AiModels(), worker).TranslateAsync(["hello"], "en", "vi"));
        Assert.Equal("AiBusy", error.Code);
        Assert.Empty(worker.Commands);
    }

    [Fact]
    public async Task Missing_nllb_never_installs_or_requires_whisper_or_qwen()
    {
        var models = new AiModels(); models.Items.RemoveAll(m => m.Descriptor.Id == ModelManifest.Translator);
        var worker = new AiFakeClient();
        var error = await Assert.ThrowsAsync<AiWorkerException>(() => new TextTranslationService(models, worker).TranslateAsync(["hello"], "auto", "vi"));
        Assert.Equal("ModelMissing", error.Code); Assert.Contains("NLLB-600M", error.Message);
        Assert.Empty(worker.Commands); Assert.False(worker.Activities.IsBusy);
    }

    [Fact]
    public async Task Cancel_and_worker_failure_release_activity()
    {
        var worker = new AiFakeClient();
        worker.Handle = (_, _, _, _) => throw new AiWorkerException("ModelMissing", "test");
        var service = new TextTranslationService(new AiModels(), worker);
        await Assert.ThrowsAsync<AiWorkerException>(() => service.TranslateAsync(["hello"], "en", "vi"));
        Assert.False(worker.Activities.IsBusy);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.TranslateAsync(["hello"], "en", "vi", cancel.Token));
        Assert.False(worker.Activities.IsBusy);
    }

    [Theory]
    [InlineData(0)] [InlineData(2)]
    public async Task Invalid_reply_count_rejected(int count)
    {
        var worker = new AiFakeClient();
        worker.Handle = (kind, _, _, _) => Task.FromResult(AiFakeClient.Reply(kind == "LoadTextTranslator" ? "ModelsLoaded" : "TextTranslated",
            new { translations = Enumerable.Repeat("dịch", count).ToArray() }));
        var error = await Assert.ThrowsAsync<AiWorkerException>(() => new TextTranslationService(new AiModels(), worker).TranslateAsync(["hello"], "en", "vi"));
        Assert.Equal("BadResponse", error.Code); Assert.False(worker.Activities.IsBusy);
    }

    [Fact]
    public async Task Real_host_correlates_text_reply_tracks_model_and_shuts_down_when_idle()
    {
        await using var f = new AiHostFixture();
        f.Configure = w => w.Handle = (m, child) => m.Type switch
        {
            "LoadTextTranslator" => child.SendAsync("ModelsLoaded", new { }, m.MessageId),
            "TranslateText" => child.SendAsync("TextTranslated", new { translations = new[] { "xin chào" } }, m.MessageId),
            _ => child.DefaultAsync(m)
        };
        var result = await new TextTranslationService(new AiModels(), f.Host).TranslateAsync(["hello"], "en", "vi").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("xin chào", Assert.Single(result));
        Assert.True(f.Host.IsModelInUse(ModelManifest.Translator));
        f.Time.Advance(TimeSpan.FromSeconds(60));
        await f.Workers[0].Shutdown.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
