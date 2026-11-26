using NeveMedia.Domain;

namespace NeveMedia.Application.Sharing;

public sealed class CleanupCoordinator(IArtifactStore store, ICleanupService cleanup, IClock clock)
{
    public Task<IReadOnlyList<CleanupCandidate>> PreviewAsync(CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(s => Task.FromResult<IReadOnlyList<CleanupCandidate>>(
            SharingService.AllArtifacts(s).Where(a => a.Ownership == ArtifactOwnership.ManagedTemporary &&
                a.State is ArtifactState.Ready or ArtifactState.Recoverable or ArtifactState.Expiring or ArtifactState.DeletePending)
            .Select(a => new CleanupCandidate(a.Id, a.Path, a.RetainUntilUtc,
                a.RetainUntilUtc is null || a.RetainUntilUtc > clock.UtcNow,
                s.GetLeases(a.Id).Any() ? "Leased" : s.GetJobs().Any(j => j.IsActive &&
                    (j.OutputId == a.Id || j.InputIds.Contains(a.Id) || (j.OwnedPaths ?? []).Intersect(
                        s.GetFiles(a.Id).Select(f => f.Path), StringComparer.OrdinalIgnoreCase).Any()))
                    ? "ActiveJob" : a.CleanupDeferredReason)).ToArray()), cancellationToken);

    /// <summary>The UI must display PreviewAsync and explicitly select unexpired candidates before calling this.</summary>
    public async Task<IReadOnlyDictionary<string, CleanupOutcome>> DeleteSelectedAsync(IEnumerable<string> selectedIds,
        CancellationToken cancellationToken = default)
    {
        var results = new Dictionary<string, CleanupOutcome>();
        foreach (var id in selectedIds.Distinct())
            results[id] = await cleanup.DeleteAsync(id, ignoreRetention: true, cancellationToken).ConfigureAwait(false);
        return results;
    }
}
