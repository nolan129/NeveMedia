using NeveMedia.Domain;

namespace NeveMedia.Application;

public sealed class CleanupService(IArtifactStore store, IClock clock, ICacheRoots roots,
    IClipboardState clipboard, IArtifactFileSystem fileSystem) : ICleanupService
{
    public Task<CleanupReport> RunAsync(CancellationToken cancellationToken = default) => store.ExecuteAsync(async session =>
    {
        var results = new List<CleanupOutcome>();
        // Keyset is stable because cleanup retains artifact tombstones.
        for (var offset = 0; ; offset += 100)
        {
            var page = session.ListArtifacts(offset);
            foreach (var artifact in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(await CleanAsync(session, artifact, false, cancellationToken));
            }
            if (page.Count < 100) break;
        }
        return new CleanupReport(results.Count(r => r == CleanupOutcome.Deleted),
            results.Count(r => r is CleanupOutcome.Deferred or CleanupOutcome.UnsafePath),
            results.Count(r => r == CleanupOutcome.DeletePending),
            results.Count(r => r is CleanupOutcome.Protected or CleanupOutcome.Leased or CleanupOutcome.NotEligible));
    }, cancellationToken);

    public Task<CleanupOutcome> DeleteAsync(string artifactId, bool ignoreRetention = false,
        CancellationToken cancellationToken = default) => store.ExecuteAsync(session =>
        CleanAsync(session, session.FindArtifact(artifactId) ?? throw new KeyNotFoundException(artifactId),
            ignoreRetention, cancellationToken), cancellationToken);

    private async Task<CleanupOutcome> CleanAsync(IArtifactStoreSession session, MediaArtifact artifact,
        bool ignoreRetention, CancellationToken cancellationToken)
    {
        if (artifact.Ownership != ArtifactOwnership.ManagedTemporary) return CleanupOutcome.Protected;
        if (artifact.State is not (ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.Expiring or ArtifactState.DeletePending))
            return CleanupOutcome.NotEligible;
        if (session.GetLeases(artifact.Id).Any(l => l.Revision == artifact.Revision)) return CleanupOutcome.Leased;
        var intent = session.GetPendingDeletions().SingleOrDefault(i => i.ArtifactId == artifact.Id);
        var deleting = intent is not null || artifact.State == ArtifactState.DeletePending;
        if (!deleting && !ignoreRetention && (artifact.RetainUntilUtc is null || artifact.RetainUntilUtc > clock.UtcNow))
            return CleanupOutcome.NotEligible;

        var previous = artifact.ExpiryOriginState ?? (artifact.State == ArtifactState.Recoverable || artifact.IntegrityStatus != IntegrityStatus.Verified
            ? ArtifactState.Recoverable : ArtifactState.Ready);
        if (artifact.State is ArtifactState.Ready or ArtifactState.Recoverable)
        {
            artifact = artifact.TransitionTo(ArtifactState.Expiring) with { CleanupDeferredReason = null, ExpiryOriginState = previous };
            session.SaveArtifact(artifact);
        }
        var files = intent?.Files ?? session.GetFiles(artifact.Id);
        try
        {
            if (files.Count == 0 || !files.Any(f => string.Equals(f.Path, artifact.Path, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Artifact file manifest is incomplete.");
            foreach (var file in files)
            {
                if (file.ArtifactId != artifact.Id || file.Ownership != ArtifactOwnership.ManagedTemporary)
                    throw new InvalidOperationException("Manifest contains protected or unrelated files.");
                roots.EnsureManagedPath(file.Path);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Defer(session, artifact, previous, "UnsafeManagedPath", deleting);
            return CleanupOutcome.UnsafePath;
        }

        var packets = session.GetClipboardPackets(artifact.Id).Where(p => p.State == ClipboardPacketState.Published).ToArray();
        var clipboardResult = await clipboard.PrepareForDeletionAsync(files.Select(f => f.Path).ToArray(), packets, cancellationToken);
        if (clipboardResult is ClipboardCleanupResult.Busy or ClipboardCleanupResult.ForeignReference)
        {
            Defer(session, artifact, previous, clipboardResult.ToString(), deleting);
            return CleanupOutcome.Deferred;
        }
        if (clipboardResult == ClipboardCleanupResult.AppPacketRevoked)
            foreach (var packet in packets) session.SaveClipboardPacket(packet.TransitionTo(ClipboardPacketState.Revoked));

        // This autocommit MUST reach durable storage before the first filesystem mutation.
        intent ??= new DeletionIntent(EntityId.New(), artifact.Id, artifact.Revision, files, clock.UtcNow);
        session.SaveDeletionIntent(intent);
        if (artifact.State != ArtifactState.DeletePending)
        {
            artifact = artifact.TransitionTo(ArtifactState.DeletePending);
            session.SaveArtifact(artifact);
        }
        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                roots.EnsureManagedPath(file.Path);
                fileSystem.Delete(file.Path); // Missing files are an idempotent success; no recursive delete.
            }
            if (files.Any(f => fileSystem.Exists(f.Path))) throw new IOException("Artifact still exists after deletion.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            session.SaveArtifact(artifact with { CleanupDeferredReason = "DeleteRetry: " + ex.GetType().Name });
            return CleanupOutcome.DeletePending;
        }
        session.CompleteDeletion(intent, artifact.TransitionTo(ArtifactState.Deleted) with { CleanupDeferredReason = null }, clock.UtcNow);
        return CleanupOutcome.Deleted;
    }

    private static void Defer(IArtifactStoreSession session, MediaArtifact artifact, ArtifactState previous, string reason, bool deleting)
    {
        if (!deleting && artifact.State == ArtifactState.Expiring) artifact = artifact.TransitionTo(previous);
        else if (artifact.State == ArtifactState.Expiring) artifact = artifact.TransitionTo(ArtifactState.DeletePending);
        session.SaveArtifact(artifact with { CleanupDeferredReason = reason });
    }
}
