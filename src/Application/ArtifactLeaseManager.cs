using NeveMedia.Domain;

namespace NeveMedia.Application;

public sealed class ArtifactLeaseManager(IArtifactStore store, IClock clock) : IArtifactLeaseManager
{
    public Task<OperationLease> AcquireAsync(string artifactId, int revision, LeaseKind kind, ProcessIdentity owner,
        string? jobId = null, CancellationToken cancellationToken = default) => store.ExecuteAsync(session =>
    {
        var artifact = session.FindArtifact(artifactId) ?? throw new KeyNotFoundException(artifactId);
        if (artifact.Revision != revision) throw new InvalidOperationException("Artifact revision changed.");
        var allowed = kind switch
        {
            LeaseKind.Capture => artifact.State == ArtifactState.Writing,
            LeaseKind.Finalize => artifact.State is ArtifactState.Writing or ArtifactState.Finalizing or ArtifactState.Recoverable,
            _ => artifact.State == ArtifactState.Ready && artifact.IntegrityStatus == IntegrityStatus.Verified
        };
        if (!allowed) throw new InvalidOperationException("Artifact is not available for this operation.");
        if (owner.Pid <= 0 || owner.StartedUtc == default) throw new ArgumentException("A full process identity is required.", nameof(owner));
        var lease = new OperationLease(EntityId.New(), artifactId, revision, kind, owner, jobId, clock.UtcNow, clock.UtcNow);
        session.SaveLease(lease);
        return Task.FromResult(lease);
    }, cancellationToken);

    public Task HeartbeatAsync(string leaseId, ProcessIdentity owner, CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(session =>
        {
            var lease = OwnedLease(session, leaseId, owner);
            session.SaveLease(lease with { HeartbeatUtc = clock.UtcNow > lease.HeartbeatUtc ? clock.UtcNow : lease.HeartbeatUtc });
            return Task.FromResult(true);
        }, cancellationToken);

    public Task ReleaseAsync(string leaseId, ProcessIdentity owner, CancellationToken cancellationToken = default) =>
        store.ExecuteAsync(session =>
        {
            var lease = session.GetLeases().SingleOrDefault(l => l.Id == leaseId);
            if (lease is not null)
            {
                if (lease.OwnerProcessIdentity != owner) throw new InvalidOperationException("Lease belongs to another process.");
                session.RemoveLease(leaseId);
            }
            return Task.FromResult(true);
        }, cancellationToken);

    private static OperationLease OwnedLease(IArtifactStoreSession session, string id, ProcessIdentity owner)
    {
        var lease = session.GetLeases().SingleOrDefault(l => l.Id == id) ?? throw new KeyNotFoundException(id);
        if (lease.OwnerProcessIdentity != owner) throw new InvalidOperationException("Lease belongs to another process.");
        return lease;
    }
}
