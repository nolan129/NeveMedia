using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

public sealed class TextTranslationService(IModelManager models, IAiWorkerClient worker, IGlossaryStore? glossaryStore = null) : ITextTranslationService
{
    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLanguage,
        string targetLanguage, CancellationToken cancellationToken = default)
    {
        var snapshot = texts.ToArray();
        if (snapshot.Length is < 1 or > 64 || snapshot.Any(string.IsNullOrWhiteSpace) ||
            snapshot.Sum(t => (long)t.Length) > 32768 || string.IsNullOrWhiteSpace(sourceLanguage) || string.IsNullOrWhiteSpace(targetLanguage))
            throw new ArgumentException("Văn bản hoặc ngôn ngữ dịch không hợp lệ (1–64 đoạn, tối đa 32768 ký tự).");
        return Task.Run(() => TranslateCoreAsync(snapshot, sourceLanguage, targetLanguage, cancellationToken), cancellationToken);
    }

    private async Task<IReadOnlyList<string>> TranslateCoreAsync(string[] texts, string source, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var activity = worker.Activities.TryEnterText();
        if (activity is null) throw new AiWorkerException("AiBusy", "AI đang bận phụ đề trực tiếp, job file hoặc kiểm tra model. Hãy chờ tác vụ kết thúc.");
        var model = (await models.ListAsync(ct)).FirstOrDefault(m => m.Descriptor.Id == ModelManifest.Translator &&
            m.State == ModelInstallState.Installed && m.Path is not null);
        if (model is null) throw new AiWorkerException("ModelMissing",
            "Chưa cài model dịch NLLB-600M local. Mở Cài đặt > Model & Tài nguyên để cài NLLB (không cần API key).");
        return await worker.RunExclusiveAsync(async (session, token) =>
        {
            var glossary = glossaryStore is null ? GlossaryDocument.Empty : await glossaryStore.LoadAsync(token);
            await session.CommandAsync("LoadTextTranslator", new
            {
                translator = new { id = model.Descriptor.Id, path = model.Path, kind = "nllb", device = "cpu", computeType = "int8" }
            }, cancellationToken: token);
            var glossaryPayload = await WorkerGlossary.PrepareAsync(session, glossary, token);
            var reply = await session.CommandAsync("TranslateText", new
            {
                jobId = Guid.NewGuid().ToString(), texts, sourceLanguage = source, targetLanguage = target,
                glossary = glossaryPayload.Entries, glossaryRef = glossaryPayload.Reference
            }, cancellationToken: token);
            if (reply.Type == "JobCancelled") throw new OperationCanceledException(token);
            var result = reply.Read<TextResult>();
            if (reply.Type != "TextTranslated" || result.Translations is null || result.Translations.Count != texts.Length ||
                result.Translations.Any(string.IsNullOrWhiteSpace))
                throw new AiWorkerException("BadResponse", "Worker AI trả danh sách bản dịch không hợp lệ.");
            return result.Translations;
        }, ct);
    }
    private sealed record TextResult(IReadOnlyList<string>? Translations);
}
