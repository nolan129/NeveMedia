using System.Collections.Concurrent;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Windows;

[SupportedOSPlatform("windows")]
public sealed class DpapiTranslationKeyStore : ITranslationKeyStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NeveMedia.TranslationKeys.v1");
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string path;
    private readonly SemaphoreSlim gate;

    /// <param name="filePath">Key file inside the application's per-user data directory.</param>
    public DpapiTranslationKeyStore(string filePath)
    {
        path = Path.GetFullPath(filePath);
        gate = Gates.GetOrAdd(path, _ => new(1));
    }

    public async Task<bool> HasKeyAsync(string engineId, CancellationToken cancellationToken = default) =>
        await GetKeyAsync(engineId, cancellationToken) is not null;

    public async Task<string?> GetKeyAsync(string engineId, CancellationToken cancellationToken = default)
    {
        ValidateEngine(engineId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var keys = await ReadAsync(cancellationToken);
            if (!keys.TryGetValue(engineId, out string? encrypted)) return null;
            byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(encrypted), Entropy, DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { gate.Release(); }
    }

    public async Task SetKeyAsync(string engineId, string apiKey, CancellationToken cancellationToken = default)
    {
        ValidateEngine(engineId);
        if (apiKey is null || apiKey.Length is < 20 or > 256 || apiKey.Any(char.IsWhiteSpace))
            throw new ArgumentException("API key phải có 20–256 ký tự và không chứa khoảng trắng hoặc xuống dòng.", nameof(apiKey));
        byte[] bytes = Encoding.UTF8.GetBytes(apiKey);
        string encrypted;
        try { encrypted = Convert.ToBase64String(ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        await ChangeAsync(engineId, encrypted, cancellationToken);
    }

    public Task ClearKeyAsync(string engineId, CancellationToken cancellationToken = default)
    {
        ValidateEngine(engineId);
        return ChangeAsync(engineId, null, cancellationToken);
    }

    private async Task ChangeAsync(string engineId, string? encrypted, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var keys = await ReadAsync(ct);
            if (encrypted is null) keys.Remove(engineId); else keys[engineId] = encrypted;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(keys), ct);
                ct.ThrowIfCancellationRequested();
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        finally { gate.Release(); }
    }

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(path)) return [];
        var keys = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(path, ct));
        if (keys is null || keys.Any(p => !TranslationEngines.IsCloud(p.Key) || string.IsNullOrWhiteSpace(p.Value)))
            throw new JsonException("File API key dịch không hợp lệ.");
        return keys;
    }

    private static void ValidateEngine(string engineId)
    {
        if (!TranslationEngines.IsCloud(engineId)) throw new ArgumentException("Engine dịch cloud không hợp lệ.", nameof(engineId));
    }
}
