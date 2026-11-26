using NeveMedia.Domain;

namespace NeveMedia.Application;

public sealed class CleanupService(IArtifactStore store, IClock clock, ICacheRoots roots,
    IClipboardState clipboard, IArtifactFileSystem fileSystem) : ICleanupService
{
    private sealed record PreparedDeletion(MediaArtifact Artifact, DeletionIntent Intent);

    public Task<CleanupReport> RunAsync(CancellationToken cancellationToken = default) => store.ExecuteAsync(async session =>
    {
        var results = new List<CleanupOutcome>();
        // Tombstones keep pagination stable. Each bounded page uses two durable metadata commits:
        // every intent precedes filesystem mutations, every completion follows verified absence.
        for (var offset = 0; ; offset += 100)
        {
            var page = session.ListArtifacts(offset);
            results.AddRange(await ProcessPageAsync(session, page, false, cancellationToken));
            if (page.Count < 100) break;
        }
        return new CleanupReport(results.Count(r => r == CleanupOutcome.Deleted),
            results.Count(r => r is CleanupOutcome.Deferred or CleanupOutcome.UnsafePath),
            results.Count(r => r == CleanupOutcome.DeletePending),
            results.Count(r => r is CleanupOutcome.Protected or CleanupOutcome.Leased or CleanupOutcome.NotEligible));
    }, cancellationToken);

    public Task<CleanupOutcome> DeleteAsync(string artifactId, bool ignoreRetention = false,
        CancellationToken cancellationToken = default) => store.ExecuteAsync(async session =>
        (await ProcessPageAsync(session, [session.FindArtifact(artifactId) ?? throw new KeyNotFoundException(artifactId)],
            ignoreRetention, cancellationToken)).Single(), cancellationToken);

    private async Task<IReadOnlyList<CleanupOutcome>> ProcessPageAsync(IArtifactStoreSession session,
        IReadOnlyList<MediaArtifact> artifacts, bool ignoreRetention, CancellationToken cancellationToken)
    {
        var results = new List<CleanupOutcome>();
        var prepared = new List<PreparedDeletion>();
        await session.AtomicAsync(async () =>
        {
            foreach (var artifact in artifacts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await PrepareAsync(session, artifact, ignoreRetention, prepared, cancellationToken);
                if (result is not null) results.Add(result.Value);
            }
        });
        var completions = new List<(PreparedDeletion Deletion, string? Error)>();
        foreach (var deletion in prepared)
        {
            try
            {
                foreach (var file in deletion.Intent.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    roots.EnsureManagedPath(file.Path);
                    fileSystem.Delete(file.Path);
                }
                if (deletion.Intent.Files.Any(f => fileSystem.Exists(f.Path))) throw new IOException("Artifact still exists after deletion.");
                completions.Add((deletion, null));
                results.Add(CleanupOutcome.Deleted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                completions.Add((deletion, "DeleteRetry: " + ex.GetType().Name));
                results.Add(CleanupOutcome.DeletePending);
            }
        }
        if (completions.Count > 0)
            await session.AtomicAsync(() =>
            {
                foreach (var (deletion, error) in completions)
                {
                    if (error is null)
                        session.CompleteDeletion(deletion.Intent, deletion.Artifact.TransitionTo(ArtifactState.Deleted)
                            with { CleanupDeferredReason = null }, clock.UtcNow);
                    else session.SaveArtifact(deletion.Artifact with { CleanupDeferredReason = error });
                }
                return Task.CompletedTask;
            });
        return results;
    }

    private async Task<CleanupOutcome?> PrepareAsync(IArtifactStoreSession session, MediaArtifact artifact,
        bool ignoreRetention, List<PreparedDeletion> prepared, CancellationToken cancellationToken)
    {
        if (artifact.Ownership != ArtifactOwnership.ManagedTemporary) return CleanupOutcome.Protected;
        if (artifact.State is not (ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.Expiring or ArtifactState.DeletePending))
            return CleanupOutcome.NotEligible;
        if (session.GetLeases(artifact.Id).Any(l => l.Revision == artifact.Revision) || session.GetJobs().Any(j =>
            j.IsActive && (j.OutputId == artifact.Id || j.InputIds.Contains(artifact.Id) ||
                (j.OwnedPaths ?? []).Intersect(session.GetFiles(artifact.Id).Select(f => f.Path), StringComparer.OrdinalIgnoreCase).Any())))
            return CleanupOutcome.Leased;
        var intent = session.GetPendingDeletions().SingleOrDefault(i => i.ArtifactId == artifact.Id);
        var deleting = intent is not null || artifact.State == ArtifactState.DeletePending;
        if (!deleting && !ignoreRetention && (artifact.RetainUntilUtc is null || artifact.RetainUntilUtc > clock.UtcNow))
            return CleanupOutcome.NotEligible;
        var previous = artifact.State is ArtifactState.Ready or ArtifactState.Recoverable ? artifact.State
            : artifact.ExpiryOriginState ?? (artifact.IntegrityStatus == IntegrityStatus.Verified ? ArtifactState.Ready : ArtifactState.Recoverable);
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
        intent ??= new DeletionIntent(EntityId.New(), artifact.Id, artifact.Revision, files, clock.UtcNow);
        session.SaveDeletionIntent(intent);
        if (artifact.State != ArtifactState.DeletePending)
        {
            artifact = artifact.TransitionTo(ArtifactState.DeletePending);
            session.SaveArtifact(artifact);
        }
        prepared.Add(new(artifact, intent));
        return null;
    }

    private static void Defer(IArtifactStoreSession session, MediaArtifact artifact, ArtifactState previous, string reason, bool deleting)
    {
        if (!deleting && artifact.State == ArtifactState.Expiring) artifact = artifact.TransitionTo(previous);
        else if (artifact.State == ArtifactState.Expiring) artifact = artifact.TransitionTo(ArtifactState.DeletePending);
        session.SaveArtifact(artifact with { CleanupDeferredReason = reason, ExpiryOriginState = deleting ? artifact.ExpiryOriginState : null });
    }
}
