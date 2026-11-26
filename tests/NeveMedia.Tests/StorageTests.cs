using Microsoft.Data.Sqlite;
using NeveMedia.Application;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Tests;

public class StorageTests
{
    [Fact]
    public async Task Sqlite_roundtrip_preserves_integer_microseconds_and_ownership()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(ArtifactState.Finalizing, ArtifactOwnership.UserSaved);
        a = (a with { Streams = [new("video", "h264", 1280, 720)], IntegrityStatus = IntegrityStatus.Verified }).TransitionTo(ArtifactState.Ready); await f.Save(a);
        var loaded = await f.Get(a.Id); Assert.Equal(1_234_567, loaded.DurationUs); Assert.Equal(a.Bytes, loaded.Bytes);
        Assert.Equal(a.Streams, loaded.Streams); Assert.Equal(ArtifactOwnership.UserSaved, loaded.Ownership);
    }
    [Fact]
    public async Task Schema_enables_foreign_keys_and_rejects_future_version()
    {
        using var f = new StorageFixture(); await f.Store.InitializeAsync();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = f.Database, Pooling = false }.ToString()))
        {
            db.Open(); using var command = db.CreateCommand(); command.CommandText = "PRAGMA user_version";
            Assert.Equal(SqliteArtifactStore.SchemaVersion, Convert.ToInt32(command.ExecuteScalar()));
            command.CommandText = "PRAGMA user_version=999"; command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => f.Store.InitializeAsync()); Assert.True(File.Exists(f.Database));
    }
    [Fact]
    public async Task Version_one_migrates_without_losing_artifacts()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = f.Database, Pooling = false }.ToString()))
        {
            db.Open(); using var cmd = db.CreateCommand();
            cmd.CommandText = "DROP TABLE deletion_journal; DROP TABLE orphan_files; PRAGMA user_version=1"; cmd.ExecuteNonQuery();
        }
        await f.Store.InitializeAsync(); Assert.Equal(a.Id, (await f.Get(a.Id)).Id);
        Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetPendingDeletions())));
    }
    [Fact]
    public async Task Lease_requires_existing_artifact_and_matching_revision()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => f.Leases.AcquireAsync(EntityId.New(), 1, LeaseKind.Playback, f.Owner));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Leases.AcquireAsync(a.Id, 2, LeaseKind.Playback, f.Owner));
    }
    [Fact]
    public async Task Foreign_key_rejects_lease_revision_and_missing_parent()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        await Assert.ThrowsAsync<SqliteException>(() => f.Store.ExecuteAsync(s =>
        {
            s.SaveLease(new OperationLease(EntityId.New(), a.Id, 99, LeaseKind.Playback, f.Owner, null, f.Clock.UtcNow, f.Clock.UtcNow));
            return Task.FromResult(true);
        }));
        var b = new MediaArtifact(EntityId.New(), 1, a.Path + ".derived", a.Ownership, f.Clock.UtcNow) { ParentId = EntityId.New() };
        await Assert.ThrowsAsync<SqliteException>(() => f.Save(b));
    }
    [Fact]
    public async Task Lease_heartbeat_and_release_check_full_owner_identity()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); var lease = await f.Leases.AcquireAsync(a.Id, 1, LeaseKind.Playback, f.Owner);
        f.Clock.Advance(TimeSpan.FromMinutes(1)); await f.Leases.HeartbeatAsync(lease.Id, f.Owner);
        Assert.Equal(f.Clock.UtcNow, (await f.Store.ExecuteAsync(s => Task.FromResult(s.GetLeases(a.Id).Single()))).HeartbeatUtc);
        var foreign = f.Owner with { StartedUtc = f.Owner.StartedUtc.AddSeconds(1) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Leases.ReleaseAsync(lease.Id, foreign));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Leases.HeartbeatAsync(lease.Id, foreign));
        await f.Leases.ReleaseAsync(lease.Id, f.Owner); await f.Leases.ReleaseAsync(lease.Id, f.Owner);
    }
    [Fact]
    public async Task Database_rejects_retention_shortening()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(expired: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Save(a with { RetainUntilUtc = f.Clock.UtcNow }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Save(a with { RetainUntilUtc = null }));
    }
    [Fact]
    public async Task Shared_content_and_manifest_are_immutable()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); a = new RetentionPolicy(f.Clock).OnShared(a); await f.Save(a);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Save(a with { Path = a.Path + ".new" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Save(a with { Bytes = a.Bytes + 1 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Save(a with { Revision = 2 }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Save(a with { HasBeenShared = false }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Save(a, [new(a.Id, a.Path, a.Ownership), new(a.Id, a.Path + ".srt", a.Ownership)]));
    }
    [Fact]
    public async Task Derived_output_cannot_reuse_parent_path()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        var derived = new MediaArtifact(EntityId.New(), 1, a.Path, a.Ownership, f.Clock.UtcNow) { ParentId = a.Id };
        await Assert.ThrowsAsync<SqliteException>(() => f.Save(derived)); Assert.Equal(a.Id, (await f.Get(a.Id)).Id);
    }
    [Fact]
    public async Task Cross_instance_coordinators_serialize_read_modify_write()
    {
        using var f = new StorageFixture(); using var other = new SqliteArtifactStore(f.Database);
        async Task Increment(IArtifactStore store) => await store.ExecuteAsync(async s =>
        {
            var value = int.Parse(s.GetSetting("counter") ?? "0"); await Task.Yield(); s.SetSetting("counter", (value + 1).ToString()); return true;
        });
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Increment(i % 2 == 0 ? f.Store : other)));
        Assert.Equal("20", await other.ExecuteAsync(s => Task.FromResult(s.GetSetting("counter"))));
    }
    [Fact]
    public async Task Coordinator_does_not_allow_lease_during_clipboard_publication()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); var entered = new TaskCompletionSource(); var release = new TaskCompletionSource();
        var service = new ArtifactService(f.Store, f.Clock, f.Files, f.Roots);
        var publication = service.ShareAsync(a.Id, async (_, _) => { entered.SetResult(); await release.Task; return true; });
        await entered.Task; var lease = f.Leases.AcquireAsync(a.Id, 1, LeaseKind.Playback, f.Owner); Assert.False(lease.IsCompleted);
        release.SetResult(); Assert.True(await publication); Assert.NotNull(await lease);
    }
    [Fact]
    public async Task Missing_artifact_is_not_published()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(); f.Files.Delete(a.Path); var called = false;
        var result = await new ArtifactService(f.Store, f.Clock, f.Files, f.Roots).ShareAsync(a.Id, (_, _) => { called = true; return Task.FromResult(true); });
        Assert.False(result); Assert.False(called); Assert.Equal(ArtifactState.Missing, (await f.Get(a.Id)).State);
    }
    [Fact]
    public async Task Failed_share_preserves_file_and_promised_retention()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        Assert.False(await new ArtifactService(f.Store, f.Clock, f.Files, f.Roots).ShareAsync(a.Id, (_, _) => Task.FromResult(false)));
        Assert.True(File.Exists(a.Path)); Assert.Equal(f.Clock.UtcNow.AddHours(24), (await f.Get(a.Id)).RetainUntilUtc);
    }
    [Fact]
    public async Task Cache_root_change_retains_registry_and_old_files()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(expired: false);
        await CacheRootRegistry.RegisterAsync(f.Store, f.Root);
        var next = Path.Combine(f.DirectoryPath, "NextCache"); Directory.CreateDirectory(next);
        var roots = await CacheRootRegistry.RegisterAsync(f.Store, next);
        Assert.Equal(next, roots.ManagedRoots[0]); Assert.Contains(f.Root, roots.ManagedRoots); roots.EnsureManagedPath(a.Path); Assert.True(File.Exists(a.Path));
    }
    [Fact]
    public async Task Cleanup_removes_temporary_cues_but_preserves_saved_cues_and_models()
    {
        using var f = new StorageFixture(); var a = await f.Artifact();
        var cue = new SubtitleCue(EntityId.New(), a.Id, null, EntityId.New(), 0, 1_000_001, "text", null, "vi", 1, CueStatus.Final, false);
        var saved = cue with { Id = EntityId.New() };
        var model = new ModelInstallation(EntityId.New(), "r1", "ct2", [], [], "license", ModelInstallationState.Installed, 1024);
        await f.Store.ExecuteAsync(s => { s.SaveSubtitleCue(cue); s.SaveSubtitleCue(saved, ArtifactOwnership.UserSaved); s.SaveModelInstallation(model); return Task.FromResult(true); });
        await f.Cleanup.DeleteAsync(a.Id);
        Assert.Equal(saved.Id, (await f.Store.ExecuteAsync(s => Task.FromResult(s.GetSubtitleCues(a.Id)))).Single().Id);
        Assert.Single(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetModelInstallations())));
    }
    [Fact]
    public async Task Quota_rejects_job_and_does_not_create_job_record()
    {
        using var f = new StorageFixture(); var service = new JobAdmissionService(f.Store, f.Cleanup, new QuotaPolicy(1000, 100));
        var job = new Job(EntityId.New(), "Capture", JobState.Queued, [], null, 0, 0, false, null);
        var result = await service.TryAdmitAsync(job, 500, 501, [new("disk", 10000, 0, 500, 501)]);
        Assert.False(result.Accepted); Assert.Empty(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetJobs())));
    }
    [Fact]
    public async Task Concurrent_job_admission_cannot_overbook_quota()
    {
        using var f = new StorageFixture(); var service = new JobAdmissionService(f.Store, f.Cleanup, new QuotaPolicy(1000, 100));
        Task<QuotaDecision> Admit() => service.TryAdmitAsync(new Job(EntityId.New(), "Capture", JobState.Queued, [], null, 0, 0, false, null),
            300, 300, [new("disk", 10000, 0, 300, 300)]);
        var results = await Task.WhenAll(Admit(), Admit()); Assert.Single(results, r => r.Accepted);
    }
    [Fact]
    public async Task Finished_job_releases_reservation_for_next_job()
    {
        using var f = new StorageFixture(); var service = new JobAdmissionService(f.Store, f.Cleanup, new QuotaPolicy(1000, 100));
        var job = new Job(EntityId.New(), "Capture", JobState.Queued, [], null, 0, 0, false, null);
        Assert.True((await service.TryAdmitAsync(job, 300, 300, [new("disk", 10000, 0, 300, 300)])).Accepted);
        await f.Store.ExecuteAsync(s => { s.SaveJob(job.TransitionTo(JobState.Cancelled)); return Task.FromResult(true); });
        Assert.True((await service.TryAdmitAsync(job with { Id = EntityId.New() }, 300, 300, [new("disk", 10000, 0, 300, 300)])).Accepted);
    }
}
