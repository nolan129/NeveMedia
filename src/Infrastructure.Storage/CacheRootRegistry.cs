using System.Text.Json;
using NeveMedia.Application;

namespace NeveMedia.Infrastructure.Storage;

public static class CacheRootRegistry
{
    private const string Key = "storage.managedRoots.v1";

    public static Task<CacheRoots> RegisterAsync(IArtifactStore store, string dedicatedRoot, CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(session =>
        {
            var registered = JsonSerializer.Deserialize<string[]>(session.GetSetting(Key) ?? "[]") ?? [];
            // New files use the first root. Old roots remain registered; no file is moved.
            var roots = new CacheRoots(new[] { dedicatedRoot }.Concat(registered));
            session.SetSetting(Key, JsonSerializer.Serialize(roots.ManagedRoots));
            return Task.FromResult(roots);
        }, cancellationToken);
}
