using System.Text.Json;
using NeveMedia.Application.Ai;

namespace NeveMedia.Infrastructure.Ai;

public sealed record ModelFile(string Name, long Bytes, string Sha256);
public sealed record ModelManifestEntry(ModelDescriptor Descriptor, IReadOnlyList<ModelFile> Files);
public sealed class ModelManifest
{
    public const string Turbo = "large-v3-turbo", Small = "small", Translator = "nllb-200-distilled-600M-ct2-int8",
        TranslatorQwen = "qwen3-4b-instruct-2507-ct2-int8";
    public IReadOnlyList<ModelManifestEntry> Models { get; }
    public ModelManifest(IEnumerable<ModelManifestEntry> models)
    {
        Models = models.ToArray();
        if (Models.Select(m => m.Descriptor.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Models.Count)
            throw new ArgumentException("Model ID trùng.");
        foreach (var m in Models)
        {
            if (!SafePart(m.Descriptor.Id) || m.Descriptor.Revision.Length != 40 || !m.Descriptor.Revision.All(Uri.IsHexDigit) ||
                m.Files.Count == 0 || m.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.Files.Count ||
                m.Files.Any(f => !SafePart(f.Name) || f.Bytes <= 0 || f.Sha256.Length != 64 || !f.Sha256.All(Uri.IsHexDigit)) ||
                m.Descriptor.InstalledBytes != m.Files.Sum(f => f.Bytes)) throw new ArgumentException("Manifest model chưa ghim đủ revision/file/size/SHA256.");
        }
    }
    private static bool SafePart(string name) => !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
    public static ModelManifest LoadDefault()
    {
        using var stream = typeof(ModelManifest).Assembly.GetManifestResourceStream("NeveMedia.Ai.Models.json") ?? throw new IOException("Thiếu manifest model AI.");
        return new(JsonSerializer.Deserialize<ModelManifestEntry[]>(stream, AiMessage.Json) ?? []);
    }
}

public interface IAiDiskSpace { long FreeBytes(string path); }
public sealed class AiDiskSpace : IAiDiskSpace
{ public long FreeBytes(string path) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace; }
