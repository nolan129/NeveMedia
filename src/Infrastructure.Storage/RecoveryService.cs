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
        // Parse all manifests before any destructive action. Unknown versions/corruption fail closed.
        var snapshots = manifests.ReadAll();
        var counts = await store.ExecuteAsync(async session =>
        {
            foreach (var snapshot in snapshots)
            {
                if (!session.GetSessions().Any(s => s.Id == snapshot.Session.Id)) session.SaveSession(snapshot.Session);
                foreach (var job in snapshot.Jobs)
                    if (!session.GetJobs().Any(j => j.Id == job.Id)) session.SaveJob(job);
                foreach (var artifact in snapshot.Artifacts)
                {
                    if (session.FindArtifact(artifact.Id) is not null) continue;
                    var associated = snapshot.Files.Where(f => f.ArtifactId == artifact.Id).ToArray();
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
            }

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
                if (session.FindArtifact(id) is not null) continue; // Includes tombstones: never resurrect a deleted recovery.
                var destination = Path.Combine(roots.ManagedRoots[0], "Artifacts", id, "recovered.mp4");
                var partial = destination + ".partial";
                var jobId = StableId("recovery-job:" + artifact.Id + ":" + artifact.Revision);
                var previousJob = session.GetJobs().SingleOrDefault(j => j.Id == jobId);
                if (previousJob?.IsActive == true) continue;
                var job = previousJob ?? new Job(jobId, "RecoveryCopy", JobState.Queued, [artifact.Id], id,
                    0, 0, false, null, ProcessLivenessProbe.Current, [partial, destination]);
                if (previousJob is null) session.SaveJob(job);
                // Failed job retries reuse the owned output; never overwrite a complete recovered artifact.
                roots.EnsureManagedPath(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (!File.Exists(destination))
                {
                    if (File.Exists(partial))
                    {
                        if (previousJob is null) throw new InvalidDataException("Unowned recovery partial must be inspected manually.");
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
                session.SaveArtifact(recoveredArtifact);
                if (job.State == JobState.Queued)
                {
                    job = job.TransitionTo(JobState.Running);
                    session.SaveJob(job);
                    session.SaveJob(job.TransitionTo(JobState.Succeeded) with { Progress = 1 });
                }
                session.SaveArtifact(new RetentionPolicy(clock).OnRecoverable(artifact.TransitionTo(ArtifactState.Recoverable))
                    with { CleanupDeferredReason = "RecoverySource:" + id });
                recovered++;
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
