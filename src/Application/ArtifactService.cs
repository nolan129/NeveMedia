using NeveMedia.Domain;

namespace NeveMedia.Application;

/// <summary>Host entry points; callers never change retention or publish outside the store coordinator.</summary>
public sealed class ArtifactService(IArtifactStore store, IClock clock, IArtifactFileSystem files, ICacheRoots roots)
{
    public Task<MediaArtifact> ExtendAsync(string id, TimeSpan extension, CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(session =>
        {
            var artifact = new RetentionPolicy(clock).Extend(Find(session, id), extension);
            session.SaveArtifact(artifact);
            return Task.FromResult(artifact);
        }, cancellationToken);

    /// <summary>Publisher executes within the coordinator. Retention is committed BEFORE clipboard/drag publication,
    /// so a crash after publication cannot leave the promised file with a shorter TTL.</summary>
    public Task<bool> ShareAsync(string id, Func<MediaArtifact, CancellationToken, Task<bool>> publish,
        CancellationToken cancellationToken = default) => store.ExecuteAsync(async session =>
        {
            var artifact = Find(session, id);
            artifact.EnsureReady();
            if (!files.Exists(artifact.Path))
            {
                session.SaveArtifact(artifact.TransitionTo(ArtifactState.Missing));
                return false;
            }
            artifact = new RetentionPolicy(clock).OnShared(artifact);
            session.SaveArtifact(artifact);
            return await publish(artifact, cancellationToken);
        }, cancellationToken);

    public void ValidateSaveDestination(string path) => roots.EnsureSaveDestination(path);
    private static MediaArtifact Find(IArtifactStoreSession session, string id) => session.FindArtifact(id) ?? throw new KeyNotFoundException(id);
}
