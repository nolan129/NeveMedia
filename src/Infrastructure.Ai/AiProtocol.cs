using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Ai;

public sealed class AiWorkerException(string code, string message) : IOException(message)
{ public string Code { get; } = code; }

public sealed record AiMessage(int ProtocolVersion, string MessageId, string CorrelationId, string SessionId,
    long Sequence, string Type, JsonElement Payload)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    public static AiMessage Create(string type, object payload, string sessionId, long sequence, string? correlationId = null, string? messageId = null)
    {
        string id = messageId ?? EntityId.New();
        return new(1, id, correlationId ?? id, sessionId, sequence, type, JsonSerializer.SerializeToElement(payload, Json));
    }
    public T Read<T>() => Payload.Deserialize<T>(Json) ?? throw new AiWorkerException("InvalidPayload", "Worker trả dữ liệu rỗng.");
}

/// <summary>Bounded NDJSON: one reader, serialized writers, no transcript logging.</summary>
public sealed class AiNdjsonConnection(Stream stream) : IAsyncDisposable
{
    public const int MaxMessageBytes = 256 * 1024;
    private readonly byte[] buffer = new byte[8192];
    private readonly SemaphoreSlim writer = new(1);
    private int offset, count;
    public async Task<AiMessage?> ReadAsync(CancellationToken ct = default)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (offset == count)
            {
                count = await stream.ReadAsync(buffer, ct); offset = 0;
                if (count == 0)
                {
                    if (line.Length != 0) throw new AiWorkerException("TruncatedMessage", "Worker đóng pipe giữa thông điệp.");
                    return null;
                }
            }
            int end = Array.IndexOf(buffer, (byte)'\n', offset, count - offset);
            int length = (end < 0 ? count : end) - offset;
            if (line.Length + length > MaxMessageBytes) throw new AiWorkerException("MessageTooLarge", "Thông điệp AI vượt 256 KiB.");
            line.Write(buffer, offset, length); offset += length;
            if (end < 0) continue;
            offset++;
            try
            {
                _ = new UTF8Encoding(false, true).GetCharCount(line.GetBuffer(), 0, (int)line.Length);
                using var doc = JsonDocument.Parse(line.GetBuffer().AsMemory(0, (int)line.Length));
                RejectDuplicates(doc.RootElement);
                foreach (string field in new[] { "protocolVersion", "messageId", "correlationId", "sessionId", "sequence", "type", "payload" })
                    if (!doc.RootElement.TryGetProperty(field, out _)) throw new JsonException("Missing envelope field");
                var message = doc.RootElement.Deserialize<AiMessage>(AiMessage.Json) ?? throw new JsonException();
                Validate(message);
                return message;
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException or ArgumentException or InvalidOperationException)
            { throw new AiWorkerException("InvalidEnvelope", "Thông điệp AI sai định dạng v1."); }
        }
    }

    public async Task WriteAsync(AiMessage message, CancellationToken ct = default)
    {
        Validate(message);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message, AiMessage.Json);
        if (bytes.Length > MaxMessageBytes) throw new AiWorkerException("MessageTooLarge", "Thông điệp AI vượt 256 KiB.");
        await writer.WaitAsync(ct);
        try { await stream.WriteAsync(bytes, ct); await stream.WriteAsync("\n"u8.ToArray(), ct); await stream.FlushAsync(ct); }
        finally { writer.Release(); }
    }
    private static void Validate(AiMessage m)
    {
        if (m.ProtocolVersion != 1 || m.Sequence < 0 || string.IsNullOrWhiteSpace(m.Type) || m.Type.Length > 100 || m.Payload.ValueKind != JsonValueKind.Object)
            throw new AiWorkerException("InvalidEnvelope", "Thông điệp AI sai định dạng v1.");
        EntityId.Validate(m.MessageId); EntityId.Validate(m.SessionId); EntityId.Validate(m.CorrelationId);
    }
    private static void RejectDuplicates(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject()) { if (!names.Add(p.Name)) throw new JsonException(); RejectDuplicates(p.Value); }
        }
        else if (e.ValueKind == JsonValueKind.Array) foreach (var item in e.EnumerateArray()) RejectDuplicates(item);
    }
    public ValueTask DisposeAsync() => stream.DisposeAsync();
}
