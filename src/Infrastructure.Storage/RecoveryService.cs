using System.Security.Cryptography;
using System.Text;
using NeveMedia.Application;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Storage;

public sealed record RecoveryReport(int DeadLeasesRemoved, int RecoveredArtifacts, int MissingArtifacts,
    int Orphans, CleanupReport Cleanup);

public sealed class RecoveryService(IArtifactStore store, IClock clock, CacheRoots roots, ISessionManifestStore manifests,
    IProcessLiveness processes, IRecoveryProbe probe, IArtifactFileSystem files, ICleanupService cleanup)
{
    public async Task<RecoveryReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var counts = await store.ExecuteAsync(async session =>
        {
            // Parse under the same coordinator used by manifest writers. Fail closed before cleanup.
            var snapshots = manifests.ReadAll();
            await session.AtomicAsync(async () =>
            {
                foreach (var snapshot in snapshots)
                    if (!session.GetSessions().Any(s => s.Id == snapshot.Session.Id)) session.SaveSession(snapshot.Session);
                foreach (var job in snapshots.SelectMany(s => s.Jobs))
                    if (!session.GetJobs().Any(j => j.Id == job.Id)) session.SaveJob(job);
                var remaining = snapshots.SelectMany(s => s.Artifacts).DistinctBy(a => a.Id).ToList();
                while (remaining.Count > 0)
                {
                    var artifact = remaining.FirstOrDefault(a => a.ParentId is null || session.FindArtifact(a.ParentId) is not null);
                    if (artifact is null) throw new InvalidDataException("Recovery manifests have missing or cyclic artifact parents.");
                    remaining.Remove(artifact);
                    if (session.FindArtifact(artifact.Id) is not null) continue;
                    var associated = snapshots.SelectMany(s => s.Files).Where(f => f.ArtifactId == artifact.Id).DistinctBy(f => f.Path).ToArray();
                    // Manifest recovery never grants permission to delete external/saved content.
                    if (artifact.Ownership == ArtifactOwnership.ManagedTemporary)
                        foreach (var file in associated) roots.EnsureManagedPath(file.Path);
                    var imported = artifact;
                    if (artifact.State == ArtifactState.Ready)
                    {
                        var validity = files.Exists(artifact.Path) ? await probe.InspectAsync(artifact.Path, cancellationToken) : FragmentValidity.Invalid;
                        imported = new MediaArtifact(artifact.Id, artifact.Revision, artifact.Path, artifact.Ownership,
                            artifact.CreatedUtc, files.Exists(artifact.Path) ? ArtifactState.Recoverable : ArtifactState.Missing)
                        {
                            ParentId = artifact.ParentId, SessionId = artifact.SessionId, Kind = artifact.Kind,
                            Bytes = artifact.Bytes, DurationUs = artifact.DurationUs, Streams = artifact.Streams,
                            RetainUntilUtc = artifact.RetainUntilUtc, HasBeenShared = artifact.HasBeenShared,
                            IntegrityStatus = validity == FragmentValidity.Valid ? IntegrityStatus.Unknown : IntegrityStatus.Invalid
                        };
                        if (imported.State == ArtifactState.Recoverable) imported = new RetentionPolicy(clock).OnRecoverable(imported);
                    }
                    session.SaveArtifact(imported, associated.Length == 0 ? null : associated);
                }
            });

            var removed = 0;
            foreach (var lease in session.GetLeases())
            {
                if (processes.Probe(lease.OwnerProcessIdentity) != ProcessLiveness.Dead) continue;
                session.RemoveLease(lease.Id);
                removed++;
            }
            foreach (var job in session.GetJobs().Where(j => j.IsActive && j.OwnerProcessIdentity is not null))
                if (processes.Probe(job.OwnerProcessIdentity!) == ProcessLiveness.Dead)
                    session.SaveJob(job.TransitionTo(JobState.Failed) with { ErrorCode = "OwnerProcessExited" });

            var pendingIds = session.GetPendingDeletions().Select(i => i.ArtifactId).ToHashSet();
            var recovered = 0;
            var missing = 0;
            var all = AllArtifacts(session);
            foreach (var artifact in all)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pendingIds.Contains(artifact.Id) || artifact.State is ArtifactState.Deleted or ArtifactState.DeletePending) continue;
                if (session.GetLeases(artifact.Id).Count != 0 || HasActiveOwner(session, artifact)) continue;
                if (!files.Exists(artifact.Path))
                {
                    if (artifact.State != ArtifactState.Missing)
                    {
                        session.SaveArtifact(artifact.TransitionTo(ArtifactState.Missing));
                        missing++;
                    }
                    continue;
                }
                if (artifact.Ownership != ArtifactOwnership.ManagedTemporary || artifact.State is not (ArtifactState.Writing or ArtifactState.Finalizing)) continue;
                roots.EnsureManagedPath(artifact.Path);
                var validity = await probe.InspectAsync(artifact.Path, cancellationToken);
                if (validity == FragmentValidity.Unknown) continue;
                if (validity == FragmentValidity.Invalid)
                {
                    // Only a manifest-owned invalid .partial without a live/unknown owner is eligible.
                    if (Path.GetExtension(artifact.Path).Equals(".partial", StringComparison.OrdinalIgnoreCase))
                    {
                        var invalid = artifact.TransitionTo(ArtifactState.Recoverable) with
                        { IntegrityStatus = IntegrityStatus.Invalid, RetainUntilUtc = artifact.RetainUntilUtc ?? clock.UtcNow };
                        session.SaveArtifact(invalid);
                    }
                    continue;
                }

                var id = StableId("recovered:" + artifact.Id + ":" + artifact.Revision);
                if (session.FindArtifact(id) is not null)
                {
                    // Crash after output commit but before source bookkeeping. Includes tombstones:
                    // never recreate an already deleted recovery or extend its deadline on every startup.
                    session.SaveArtifact(new RetentionPolicy(clock).OnRecoverable(artifact.TransitionTo(ArtifactState.Recoverable))
                        with { CleanupDeferredReason = "RecoverySource:" + id });
                    continue;
                }
                var destination = Path.Combine(roots.ManagedRoots[0], "Artifacts", id, "recovered.mp4");
                var partial = destination + ".partial";
                var previousJob = session.GetJobs().FirstOrDefault(j => j.Type == "RecoveryCopy" && j.OutputId == id);
                if (previousJob?.IsActive == true) continue;
                if (previousJob is not null && (!previousJob.InputIds.Contains(artifact.Id) ||
                    !(previousJob.OwnedPaths ?? []).Contains(partial, StringComparer.OrdinalIgnoreCase) ||
                    !(previousJob.OwnedPaths ?? []).Contains(destination, StringComparer.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Recovery job does not own its staging paths.");
                if (previousJob is null && (File.Exists(partial) || File.Exists(destination)))
                {
                    session.MarkOrphan(new OrphanFile(File.Exists(destination) ? destination : partial, clock.UtcNow, "UnownedRecoveryOutput"));
                    continue;
                }
                var job = new Job(EntityId.New(), "RecoveryCopy", JobState.Queued, [artifact.Id], id,
                    0, 0, false, null, ProcessLivenessProbe.Current, [partial, destination]);
                await session.AtomicAsync(() =>
                {
                    session.SaveJob(job);
                    job = job.TransitionTo(JobState.Running);
                    session.SaveJob(job);
                    return Task.CompletedTask;
                });
                // Failed job retries reuse the owned output; never overwrite a complete recovered artifact.
                roots.EnsureManagedPath(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (!File.Exists(destination))
                {
                    if (File.Exists(partial))
                    {
                        if (previousJob is null) throw new InvalidDataException("Unowned recovery partial must be inspected manually.");
                        if (AllArtifacts(session).SelectMany(a => session.GetFiles(a.Id)).Any(f => f.Path.Equals(partial, StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidOperationException("Registered artifact staging file was preserved.");
                        files.Delete(partial);
                    }
                    using (roots.GuardDeletion(artifact.Path))
                    using (var source = new FileStream(artifact.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        await source.CopyToAsync(output, cancellationToken);
                        output.Flush(flushToDisk: true);
                    }
                    File.Move(partial, destination, overwrite: false);
                }
                if (await probe.InspectAsync(destination, cancellationToken) != FragmentValidity.Valid)
                    throw new InvalidDataException("Recovery output failed verification; source was retained.");
                var recoveredArtifact = new RetentionPolicy(clock).OnRecoverable(new MediaArtifact(id, 1, destination,
                    ArtifactOwnership.ManagedTemporary, clock.UtcNow, ArtifactState.Recoverable)
                { ParentId = artifact.Id, SessionId = artifact.SessionId, Kind = artifact.Kind, Bytes = files.Length(destination) });
                await session.AtomicAsync(() =>
                {
                    session.SaveArtifact(recoveredArtifact);
                    session.SaveJob(job.TransitionTo(JobState.Succeeded) with { Progress = 1 });
                    session.SaveArtifact(new RetentionPolicy(clock).OnRecoverable(artifact.TransitionTo(ArtifactState.Recoverable))
                        with { CleanupDeferredReason = "RecoverySource:" + id });
                    return Task.CompletedTask;
                });
                recovered++;
            }
            // Job manifests can own staging files even when a crash preceded artifact creation.
            // Register them before cleanup so deletion still uses the normal ownership/journal path.
            var ownedFiles = AllArtifacts(session).SelectMany(a => session.GetFiles(a.Id)).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var job in session.GetJobs().Where(j => !j.IsActive))
            foreach (var path in job.OwnedPaths ?? [])
            {
                if (!path.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) || ownedFiles.Contains(path) || !files.Exists(path)) continue;
                if (session.GetJobs().Any(j => j.IsActive && (j.OwnedPaths ?? []).Contains(path, StringComparer.OrdinalIgnoreCase))) continue;
                roots.EnsureManagedPath(path);
                var validity = await probe.InspectAsync(path, cancellationToken);
                if (validity == FragmentValidity.Unknown) continue;
                var artifactId = StableId("job-partial:" + job.Id + ":" + path);
                if (session.FindArtifact(artifactId) is not null) continue;
                var candidate = new MediaArtifact(artifactId, 1, path, ArtifactOwnership.ManagedTemporary, clock.UtcNow, ArtifactState.Recoverable)
                {
                    Bytes = files.Length(path), IntegrityStatus = validity == FragmentValidity.Invalid ? IntegrityStatus.Invalid : IntegrityStatus.Unknown,
                    RetainUntilUtc = validity == FragmentValidity.Valid ? clock.UtcNow + RetentionPolicy.RecoveryRetention : clock.UtcNow
                };
                session.SaveArtifact(candidate);
                ownedFiles.Add(path);
                if (validity == FragmentValidity.Valid) recovered++;
            }
            var orphans = 0;
            var known = AllArtifacts(session).SelectMany(a => session.GetFiles(a.Id)).Select(f => Path.GetFullPath(f.Path))
                .Concat(session.GetJobs().SelectMany(j => j.OwnedPaths ?? [])).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots.ManagedRoots)
            {
                var directory = Path.Combine(root, "Sessions");
                if (!Directory.Exists(directory)) continue;
                roots.EnsureManagedPath(Path.Combine(directory, ".validation"));
                foreach (var path in EnumerateWithoutLinks(directory))
                {
                    if (Path.GetFileName(path) == "manifest.json" || known.Contains(Path.GetFullPath(path))) continue;
                    session.MarkOrphan(new OrphanFile(path, clock.UtcNow, "NoArtifactManifest"));
                    orphans++;
                }
            }
            return (removed, recovered, missing, orphans);
        }, cancellationToken);
        // The normal cleanup path reconciles journal intents and clipboard even after a crash.
        var result = await cleanup.RunAsync(cancellationToken);
        return new(counts.removed, counts.recovered, counts.missing, counts.orphans, result);
    }

    private static bool HasActiveOwner(IArtifactStoreSession session, MediaArtifact artifact) => session.GetJobs()
        .Any(j => j.IsActive && (j.OutputId == artifact.Id || j.InputIds.Contains(artifact.Id) ||
            (j.OwnedPaths ?? []).Contains(artifact.Path, StringComparer.OrdinalIgnoreCase)));

    private static IReadOnlyList<MediaArtifact> AllArtifacts(IArtifactStoreSession session)
    {
        var all = new List<MediaArtifact>();
        for (var offset = 0; ; offset += 100)
        {
            var page = session.ListArtifacts(offset);
            all.AddRange(page);
            if (page.Count < 100) return all;
        }
    }
    private static string StableId(string key) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)).ToString("D");
    private static IEnumerable<string> EnumerateWithoutLinks(string directory)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) { yield return entry; continue; }
            if ((attributes & FileAttributes.Directory) == 0) yield return entry;
            else foreach (var file in EnumerateWithoutLinks(entry)) yield return file;
        }
    }
}
