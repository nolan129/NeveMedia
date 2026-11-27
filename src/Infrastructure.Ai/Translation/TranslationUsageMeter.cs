using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>UTC calendar-month usage. Instances sharing a path serialize their read/modify/replace operations.</summary>
public sealed class TranslationUsageMeter : ITranslationUsageMeter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string path;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate;
    private sealed record UsageDocument(string Month, Dictionary<string, long> Characters);

    public TranslationUsageMeter(string filePath, TimeProvider? timeProvider = null)
    {
        path = Path.GetFullPath(filePath);
        clock = timeProvider ?? TimeProvider.System;
        gate = Gates.GetOrAdd(path, _ => new(1));
    }

    public async Task<TranslationUsage> GetAsync(string engineId, CancellationToken cancellationToken = default)
    {
        ValidateEngine(engineId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var usage = await ReadAsync(cancellationToken);
            return new(engineId, usage.Characters.GetValueOrDefault(engineId), engineId == TranslationEngines.GoogleNmt ? 500_000 : 0);
        }
        finally { gate.Release(); }
    }

    public async Task AddAsync(string engineId, int characters, CancellationToken cancellationToken = default)
    {
        ValidateEngine(engineId);
        if (characters < 0) throw new ArgumentOutOfRangeException(nameof(characters), "Số ký tự không được âm.");
        await gate.WaitAsync(cancellationToken);
        try
        {
            var usage = await ReadAsync(cancellationToken);
            usage.Characters[engineId] = checked(usage.Characters.GetValueOrDefault(engineId) + characters);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(usage, AiMessage.Json), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        finally { gate.Release(); }
    }

    private async Task<UsageDocument> ReadAsync(CancellationToken ct)
    {
        string month = clock.GetUtcNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (!File.Exists(path)) return new(month, []);
        var document = JsonSerializer.Deserialize<UsageDocument>(await File.ReadAllTextAsync(path, ct), AiMessage.Json);
        if (document?.Characters is null || !DateTime.TryParseExact(document.Month, "yyyy-MM", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _) || document.Characters.Any(p => !TranslationEngines.IsCloud(p.Key) || p.Value < 0))
            throw new JsonException("File bộ đếm dịch không hợp lệ.");
        return document.Month == month ? document : new(month, []);
    }

    private static void ValidateEngine(string id)
    {
        if (!TranslationEngines.IsCloud(id)) throw new ArgumentException("Engine dịch cloud không hợp lệ.", nameof(id));
    }
}
