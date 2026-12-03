using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

internal sealed record WorkerGlossary(IReadOnlyList<GlossaryEntry>? Entries, bool Reference)
{
    public static async Task<WorkerGlossary> PrepareAsync(IAiWorkerSession session, GlossaryDocument document, CancellationToken ct)
    {
        IReadOnlyList<GlossaryEntry> entries = document.Enabled ? document.Entries : [];
        if (JsonSerializer.SerializeToUtf8Bytes(entries, AiMessage.Json).Length <= 128 * 1024) return new(entries, false);
        // 2000 Unicode entries can exceed the v1 256 KiB envelope. Stage bounded
        // chunks in the exclusive model session, then reference that snapshot.
        bool reset = true;
        foreach (var chunk in entries.Chunk(64))
        {
            var reply = await session.CommandAsync("SetGlossary", new { entries = chunk, reset }, cancellationToken: ct);
            if (reply.Type != "GlossarySet") throw new AiWorkerException("InvalidGlossary", "Worker không nhận được danh sách thuật ngữ.");
            reset = false;
        }
        return new(null, true);
    }
}
