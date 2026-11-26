using NeveMedia.Application;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Tests;

public class RecoveryTests
{
    private sealed class SimulatedCrashException : Exception;

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Crash_after_intent_or_after_file_deletion_recovers_idempotently(bool deleteFile)
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        await f.Store.ExecuteAsync(s =>
        {
            s.SaveArtifact(a.TransitionTo(ArtifactState.Expiring));
            s.SaveDeletionIntent(new DeletionIntent(EntityId.New(), a.Id, 1, s.GetFiles(a.Id), f.Clock.UtcNow));
            return Task.FromResult(true);
        });
        if (deleteFile) f.Files.Delete(a.Path);
        var first = await f.Recovery().RunAsync();
        Assert.Equal(1, first.Cleanup.Deleted); Assert.Equal(ArtifactState.Deleted, (await f.Get(a.Id)).State);
        Assert.Equal(0, (await f.Recovery().RunAsync()).Cleanup.Deleted);
        Assert.False(File.Exists(a.Path));
    }
    [Fact]
    public async Task Unexpected_crash_during_delete_leaves_durable_retry_journal()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        var crashing = new FaultingFileSystem(f.Files) { Failure = new SimulatedCrashException() };
        await Assert.ThrowsAsync<SimulatedCrashException>(() => new CleanupService(f.Store, f.Clock, f.Roots, f.Clipboard, crashing).DeleteAsync(a.Id));
        var reopened = new SqliteArtifactStore(f.Database);
        Assert.Single(await reopened.ExecuteAsync(s => Task.FromResult(s.GetPendingDeletions())));
        Assert.Equal(1, (await f.Recovery().RunAsync()).Cleanup.Deleted);
        Assert.Equal(0, (await f.Recovery().RunAsync()).Cleanup.Deleted);
    }
    [Fact]
    public async Task Crash_after_first_associated_file_does_not_restore_ready()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); var aux = a.Path + ".srt"; await File.WriteAllTextAsync(aux, "cue");
        await f.Save(a, [new(a.Id, a.Path, a.Ownership), new(a.Id, aux, a.Ownership)]);
        var fs = new FaultingFileSystem(f.Files) { FailAt = 2, Failure = new SimulatedCrashException() };
        await Assert.ThrowsAsync<SimulatedCrashException>(() => new CleanupService(f.Store, f.Clock, f.Roots, f.Clipboard, fs).DeleteAsync(a.Id));
        Assert.False(File.Exists(a.Path)); f.Clipboard.Paths = [aux];
        await f.Recovery().RunAsync(); Assert.Equal(ArtifactState.DeletePending, (await f.Get(a.Id)).State); Assert.True(File.Exists(aux));
        f.Clipboard.Paths = []; await f.Recovery().RunAsync(); Assert.False(File.Exists(aux));
    }
    [Theory]
    [InlineData(ProcessLiveness.Alive)] [InlineData(ProcessLiveness.Unknown)]
    public async Task Stale_heartbeat_never_revokes_a_live_or_unknown_owner(ProcessLiveness liveness)
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        await f.Leases.AcquireAsync(a.Id, 1, LeaseKind.Playback, f.Owner); f.Clock.Advance(TimeSpan.FromDays(10)); f.Processes.Result = liveness;
        var report = await f.Recovery().RunAsync(); Assert.Equal(0, report.DeadLeasesRemoved);
        Assert.True(File.Exists(a.Path)); Assert.Single(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases(a.Id))));
    }
    [Fact]
    public async Task Only_dead_process_lease_is_removed_before_cleanup()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); await f.Leases.AcquireAsync(a.Id, 1, LeaseKind.Playback, f.Owner);
        Assert.Equal(1, (await f.Recovery().RunAsync()).DeadLeasesRemoved); Assert.False(File.Exists(a.Path));
    }
    [Fact]
    public void Real_process_identity_detects_reused_pid()
    {
        var identity = ProcessLivenessProbe.Current; var probe = new ProcessLivenessProbe();
        Assert.Equal(ProcessLiveness.Alive, probe.Probe(identity));
        Assert.Equal(ProcessLiveness.Dead, probe.Probe(identity with { StartedUtc = identity.StartedUtc.AddSeconds(-1) }));
    }
    [Fact]
    public async Task Valid_fragment_creates_new_unverified_recoverable_artifact_once()
    {
        using var f = new StorageFixture(); var session = await f.Session();
        var a = await f.Artifact(ArtifactState.Writing, path: Path.Combine(f.Root, "Sessions", session.Id, "capture.partial"), sessionId: session.Id);
        var result = await f.Recovery().RunAsync(); Assert.Equal(1, result.RecoveredArtifacts);
        var artifacts = await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts()));
        var recovered = Assert.Single(artifacts.Where(x => x.ParentId == a.Id));
        Assert.NotEqual(a.Id, recovered.Id); Assert.NotEqual(a.Path, recovered.Path); Assert.Equal(ArtifactState.Recoverable, recovered.State);
        Assert.Equal(f.Clock.UtcNow.AddDays(7), recovered.RetainUntilUtc); Assert.Equal(File.ReadAllBytes(a.Path), File.ReadAllBytes(recovered.Path));
        Assert.Throws<InvalidOperationException>(recovered.EnsureReady); Assert.Equal(0, (await f.Recovery().RunAsync()).RecoveredArtifacts);
    }
    [Theory]
    [InlineData(ProcessLiveness.Alive)] [InlineData(ProcessLiveness.Unknown)]
    public async Task Owned_partial_is_not_deleted_or_recovered_while_job_may_be_alive(ProcessLiveness liveness)
    {
        using var f = new StorageFixture(); var session = await f.Session();
        var a = await f.Artifact(ArtifactState.Writing, path: Path.Combine(f.Root, "Sessions", session.Id, "capture.partial"), sessionId: session.Id);
        var job = new Job(EntityId.New(), "Capture", JobState.Running, [], a.Id, 0, 0, false, null, f.Owner, [a.Path]);
        await f.Store.ExecuteAsync(s => { s.SaveJob(job); return Task.FromResult(true); }); f.Processes.Result = liveness; f.Probe.Result = FragmentValidity.Invalid;
        Assert.Equal(0, (await f.Recovery().RunAsync()).RecoveredArtifacts); Assert.True(File.Exists(a.Path));
        Assert.Equal(ArtifactState.Writing, (await f.Get(a.Id)).State);
    }
    [Fact]
    public async Task Invalid_owned_partial_is_cleaned_only_after_owner_is_dead()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(ArtifactState.Writing, path: Path.Combine(f.Root, "failed.partial"));
        var job = new Job(EntityId.New(), "Capture", JobState.Running, [], a.Id, 0, 0, false, null, f.Owner, [a.Path]);
        await f.Store.ExecuteAsync(s => { s.SaveJob(job); return Task.FromResult(true); }); f.Probe.Result = FragmentValidity.Invalid;
        await f.Recovery().RunAsync(); Assert.False(File.Exists(a.Path));
        Assert.Equal(JobState.Failed, (await f.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs().Single()))).State);
    }
    [Fact]
    public async Task Unknown_fragment_is_preserved_for_inspection()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(ArtifactState.Writing); f.Probe.Result = FragmentValidity.Unknown;
        await f.Recovery().RunAsync(); Assert.True(File.Exists(a.Path)); Assert.Equal(ArtifactState.Writing, (await f.Get(a.Id)).State);
    }
    [Fact]
    public async Task Unmanifested_partial_is_only_marked_orphan()
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "Sessions", EntityId.New(), "unknown.partial");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllTextAsync(path, "unowned");
        Assert.Equal(1, (await f.Recovery().RunAsync()).Orphans); Assert.True(File.Exists(path));
        await f.Recovery().RunAsync(); Assert.Single(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetOrphans())));
    }
    [Fact]
    public async Task Externally_removed_ready_artifact_becomes_missing()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(expired: false); f.Files.Delete(a.Path);
        Assert.Equal(1, (await f.Recovery().RunAsync()).MissingArtifacts); Assert.Equal(ArtifactState.Missing, (await f.Get(a.Id)).State);
    }
    [Fact]
    public async Task Missing_database_recovers_manifest_as_unverified_artifact()
    {
        using var f = new StorageFixture(); var session = await f.Session(); var a = await f.Artifact(expired: false, sessionId: session.Id);
        File.Delete(f.Database); await f.Recovery().RunAsync();
        var recovered = await f.Get(a.Id); Assert.NotNull(recovered); Assert.Equal(ArtifactState.Recoverable, recovered.State);
        Assert.Equal(f.Clock.UtcNow.AddDays(7), recovered.RetainUntilUtc); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task Deleted_tombstone_in_manifest_does_not_resurrect_after_database_loss()
    {
        using var f = new StorageFixture(); var session = await f.Session(); var a = await f.Artifact(sessionId: session.Id);
        await f.Cleanup.DeleteAsync(a.Id); File.Delete(f.Database); await f.Recovery().RunAsync();
        Assert.Equal(ArtifactState.Deleted, (await f.Get(a.Id)).State); Assert.False(File.Exists(a.Path));
    }
    [Fact]
    public async Task Corrupt_manifest_stops_recovery_before_any_cleanup()
    {
        using var f = new StorageFixture(); var session = await f.Session(); var a = await f.Artifact(sessionId: session.Id);
        var path = Path.Combine(f.Root, "Sessions", session.Id, "manifest.json"); await File.WriteAllTextAsync(path, "{broken");
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => f.Recovery().RunAsync()); Assert.True(File.Exists(a.Path));
    }
}
