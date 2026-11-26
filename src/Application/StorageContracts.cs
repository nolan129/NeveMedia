using NeveMedia.Domain;

namespace NeveMedia.Application;

public interface IClock { DateTimeOffset UtcNow { get; } }
public sealed class SystemClock : IClock { public DateTimeOffset UtcNow => DateTimeOffset.UtcNow; }

/// <summary>All operations, including clipboard publication and retention changes, use this coordinator.
/// The session is valid only during the callback. Mutations are durable before returning.</summary>
public interface IArtifactStore
{
    Task<T> ExecuteAsync<T>(Func<IArtifactStoreSession, Task<T>> action, CancellationToken cancellationToken = default);
}

public interface IArtifactStoreSession
{
    /// <summary>Group metadata changes into one durable commit. Do not mutate artifact files here:
    /// deletion intent must be committed by the time this callback returns.</summary>
    Task AtomicAsync(Func<Task> action);
    MediaArtifact? FindArtifact(string id);
    IReadOnlyList<MediaArtifact> ListArtifacts(int offset = 0, int limit = 100);
    void SaveArtifact(MediaArtifact artifact, IReadOnlyList<ArtifactFile>? files = null);
    IReadOnlyList<ArtifactFile> GetFiles(string artifactId);
    IReadOnlyList<OperationLease> GetLeases(string? artifactId = null);
    void SaveLease(OperationLease lease);
    void RemoveLease(string id);
    void SaveSession(RecordingSession session);
    IReadOnlyList<RecordingSession> GetSessions();
    void SaveJob(Job job);
    IReadOnlyList<Job> GetJobs();
    void SaveSubtitleCue(SubtitleCue cue, ArtifactOwnership ownership = ArtifactOwnership.ManagedTemporary);
    IReadOnlyList<SubtitleCue> GetSubtitleCues(string artifactId);
    void SaveModelInstallation(ModelInstallation model);
    IReadOnlyList<ModelInstallation> GetModelInstallations();
    void SaveClipboardPacket(ClipboardPacket packet);
    IReadOnlyList<ClipboardPacket> GetClipboardPackets(string artifactId);
    void SaveDeletionIntent(DeletionIntent intent);
    IReadOnlyList<DeletionIntent> GetPendingDeletions();
    void CompleteDeletion(DeletionIntent intent, MediaArtifact deleted, DateTimeOffset completedUtc);
    void MarkOrphan(OrphanFile orphan);
    IReadOnlyList<OrphanFile> GetOrphans();
    string? GetSetting(string key);
    void SetSetting(string key, string value);
}

public interface IArtifactLeaseManager
{
    Task<OperationLease> AcquireAsync(string artifactId, int revision, LeaseKind kind, ProcessIdentity owner,
        string? jobId = null, CancellationToken cancellationToken = default);
    Task HeartbeatAsync(string leaseId, ProcessIdentity owner, CancellationToken cancellationToken = default);
    Task ReleaseAsync(string leaseId, ProcessIdentity owner, CancellationToken cancellationToken = default);
}

public enum ProcessLiveness { Alive, Dead, Unknown }
public interface IProcessLiveness { ProcessLiveness Probe(ProcessIdentity identity); }

public enum ClipboardCleanupResult { Unreferenced, AppPacketRevoked, ForeignReference, Busy }
public interface IClipboardState
{
    /// <summary>Under ONE clipboard open: read a bounded marker and complete file list; revoke only if
    /// marker AND exact file list match an expected published app packet. Foreign/mixed lists stay intact.
    /// Never revoke a newer packet. Return Busy on contention; this call must be bounded.</summary>
    Task<ClipboardCleanupResult> PrepareForDeletionAsync(IReadOnlyList<string> paths,
        IReadOnlyList<ClipboardPacket> expectedPackets, CancellationToken cancellationToken = default);
}

public interface ICacheRoots
{
    IReadOnlyList<string> ManagedRoots { get; }
    void EnsureManagedPath(string path);
    void EnsureSaveDestination(string path);
}

public interface ICleanupService
{
    Task<CleanupReport> RunAsync(CancellationToken cancellationToken = default);
    Task<CleanupOutcome> DeleteAsync(string artifactId, bool ignoreRetention = false, CancellationToken cancellationToken = default);
}
public enum CleanupOutcome { Deleted, NotEligible, Leased, Deferred, DeletePending, UnsafePath, Protected }
public sealed record CleanupReport(int Deleted, int Deferred, int Pending, int Skipped);

public interface IArtifactFileSystem
{
    bool Exists(string path);
    long Length(string path);
    void Delete(string path);
}

public enum FragmentValidity { Invalid, Valid, Unknown }
public interface IRecoveryProbe
{
    Task<FragmentValidity> InspectAsync(string path, CancellationToken cancellationToken = default);
}

public interface ISessionManifestStore
{
    void Write(SessionManifest manifest);
    IReadOnlyList<SessionManifest> ReadAll();
}
