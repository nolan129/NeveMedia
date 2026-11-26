using System.Text.Json;
using NeveMedia.Application;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Storage;

public sealed class SessionManifestStore(CacheRoots roots) : ISessionManifestStore
{
    public void Write(SessionManifest manifest)
    {
        EntityId.Validate(manifest.Session.Id);
        var directory = Path.Combine(roots.ManagedRoots[0], "Sessions", manifest.Session.Id);
        var target = Path.Combine(directory, "manifest.json");
        roots.EnsureManagedPath(target);
        Directory.CreateDirectory(directory);
        // Do not erase manifest-only records during a partially completed DB reconstruction.
        // Tombstones in the new snapshot replace old records, preventing resurrection after cleanup.
        if (File.Exists(target))
        {
            using var previousStream = File.OpenRead(target);
            var previous = JsonSerializer.Deserialize<SessionManifest>(previousStream) ?? throw new InvalidDataException("Empty session manifest.");
            if (previous.SchemaVersion != 1 || previous.Session.Id != manifest.Session.Id) throw new InvalidDataException("Invalid existing manifest.");
            var currentIds = manifest.Artifacts.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            manifest = manifest with
            {
                Artifacts = manifest.Artifacts.Concat(previous.Artifacts.Where(a => !currentIds.Contains(a.Id))).ToArray(),
                Files = manifest.Files.Concat(previous.Files.Where(f => !currentIds.Contains(f.ArtifactId))).ToArray(),
                Jobs = manifest.Jobs.Concat(previous.Jobs.Where(j => !manifest.Jobs.Any(n => n.Id == j.Id))).ToArray()
            };
        }
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // One explicit durable flush after serialization, rather than flushing every small JSON write.
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, manifest);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public IReadOnlyList<SessionManifest> ReadAll()
    {
        var manifests = new List<SessionManifest>();
        foreach (var root in roots.ManagedRoots)
        {
            var sessions = Path.Combine(root, "Sessions");
            if (!Directory.Exists(sessions)) continue;
            roots.EnsureManagedPath(Path.Combine(sessions, ".validation"));
            foreach (var directory in Directory.EnumerateDirectories(sessions))
            {
                var path = Path.Combine(directory, "manifest.json");
                roots.EnsureManagedPath(path);
                if (!File.Exists(path)) continue;
                // A corrupt/unknown manifest stops recovery before any cleanup, preserving evidence.
                if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Manifest exceeds the recovery size limit.");
                using var stream = File.OpenRead(path);
                var manifest = JsonSerializer.Deserialize<SessionManifest>(stream) ?? throw new InvalidDataException("Empty session manifest.");
                if (manifest.SchemaVersion != 1) throw new InvalidDataException("Unsupported session manifest version.");
                EntityId.Validate(manifest.Session.Id);
                if (!string.Equals(Path.GetFileName(directory), manifest.Session.Id, StringComparison.Ordinal))
                    throw new InvalidDataException("Session manifest directory does not match its identity.");
                manifests.Add(manifest);
            }
        }
        return manifests;
    }
}
