using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>One setting record. Read lazily, publish immutable snapshots only after durable writes.</summary>
public sealed class GlossaryStore(IArtifactStore store) : IGlossaryStore
{
    public const string SettingKey = "ai.translation.glossary";
    private readonly SemaphoreSlim gate = new(1);
    private GlossaryDocument? cached;
    public async Task<GlossaryDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (cached is not null) return cached;
            try
            {
                string? json = await store.ExecuteAsync(s => Task.FromResult(s.GetSetting(SettingKey)), cancellationToken);
                cached = json is null ? GlossaryDocument.Empty : Glossary.Validate(
                    JsonSerializer.Deserialize<GlossaryDocument>(json, AiMessage.Json) ?? GlossaryDocument.Empty);
            }
            catch (Exception e) when (e is JsonException or ArgumentException or IOException or InvalidOperationException)
            { cached = GlossaryDocument.Empty; }
            return cached;
        }
        finally { gate.Release(); }
    }
    public async Task SaveAsync(GlossaryDocument document, CancellationToken cancellationToken = default)
    {
        var validated = Glossary.Validate(document);
        string json = JsonSerializer.Serialize(validated, AiMessage.Json);
        await gate.WaitAsync(cancellationToken);
        try
        {
            await store.ExecuteAsync(s => { s.SetSetting(SettingKey, json); return Task.FromResult(true); }, cancellationToken);
            cached = validated;
        }
        finally { gate.Release(); }
    }
}
