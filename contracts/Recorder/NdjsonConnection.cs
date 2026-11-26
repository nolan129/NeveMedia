using System.Text.Json;

namespace NeveMedia.Recorder.Protocol;

/// <summary>One reader, serialized writers; the bound applies to UTF-8 bytes excluding LF.</summary>
public sealed class NdjsonConnection(Stream stream) : IAsyncDisposable
{
    private readonly byte[] buffer = new byte[8192];
    private int offset, count;
    private readonly SemaphoreSlim writeLock = new(1);

    public async ValueTask<ControlMessage?> ReadAsync(CancellationToken cancellationToken = default)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (offset == count)
            {
                count = await stream.ReadAsync(buffer, cancellationToken);
                offset = 0;
                if (count == 0)
                {
                    if (line.Length != 0) throw new ProtocolException("TruncatedMessage", "EOF before LF");
                    return null;
                }
            }
            int end = Array.IndexOf(buffer, (byte)'\n', offset, count - offset);
            int length = (end < 0 ? count : end) - offset;
            if (line.Length + length > RecorderProtocol.MaxMessageBytes)
                throw new ProtocolException("MessageTooLarge", "Control message exceeds 256 KiB");
            line.Write(buffer, offset, length);
            offset += length;
            if (end < 0) continue;
            offset++;
            try
            {
                // Validate eagerly: JsonDocument otherwise defers decoding string values.
                _ = new System.Text.UTF8Encoding(false, true).GetCharCount(line.GetBuffer(), 0, (int)line.Length);
                using var document = JsonDocument.Parse(line.GetBuffer().AsMemory(0, (int)line.Length));
                RejectDuplicateProperties(document.RootElement);
                RecorderSchema.Validate(document.RootElement);
                var message = document.RootElement.Deserialize<ControlMessage>(RecorderProtocol.Json)
                    ?? throw new ProtocolException("InvalidEnvelope", "Null message");
                // Required value properties must be present (sequence=0 is valid).
                foreach (string property in new[] { "protocolVersion", "messageId", "correlationId", "sessionId", "sequence", "type", "payload" })
                    if (!document.RootElement.TryGetProperty(property, out _)) throw new ProtocolException("InvalidEnvelope", "Missing " + property);
                RecorderProtocol.Validate(message);
                return message;
            }
            catch (JsonException ex) { throw new ProtocolException("InvalidJson", ex.Message); }
            catch (System.Text.DecoderFallbackException ex) { throw new ProtocolException("InvalidUtf8", ex.Message); }
        }
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new ProtocolException("InvalidJson", "Duplicate JSON property");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
    }

    public async ValueTask WriteAsync(ControlMessage message, CancellationToken cancellationToken = default)
    {
        RecorderProtocol.Validate(message);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(message, RecorderProtocol.Json);
        if (bytes.Length > RecorderProtocol.MaxMessageBytes) throw new ProtocolException("MessageTooLarge", "Control message exceeds 256 KiB");
        using (var document = JsonDocument.Parse(bytes)) RecorderSchema.Validate(document.RootElement);
        await writeLock.WaitAsync(cancellationToken);
        try
        {
            await stream.WriteAsync(bytes, cancellationToken);
            await stream.WriteAsync(new byte[] { (byte)'\n' }, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally { writeLock.Release(); }
    }

    public ValueTask DisposeAsync() => stream.DisposeAsync();
}
