using Microsoft.Data.Sqlite;
using NeveMedia.Application;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Tests;

public class A1RegressionTests
{
    private sealed class SimulatedCrashException : Exception;
    private sealed class JournalCheckingFiles(StorageFixture fixture) : IArtifactFileSystem
    {
        public int Deletes { get; private set; }
        public bool Exists(string path) => fixture.Files.Exists(path);
        public long Length(string path) => fixture.Files.Length(path);
        public void Delete(string path)
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fixture.Database, Pooling = false }.ToString());
            db.Open(); using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM deletion_journal WHERE completed_utc IS NULL";
            Assert.Equal(3, Convert.ToInt32(command.ExecuteScalar()));
            fixture.Files.Delete(path); Deletes++;
        }
    }
    [Fact]
    public async Task Every_batch_intent_is_visible_to_an_independent_connection_before_first_delete()
    {
        using var f = new StorageFixture(); await f.Artifacts(3); var checking = new JournalCheckingFiles(f);
        Assert.Equal(3, (await new CleanupService(f.Store, f.Clock, f.Roots, f.Clipboard, checking).RunAsync()).Deleted);
        Assert.Equal(3, checking.Deletes);
    }
    [Fact]
    public async Task Atomic_metadata_failure_rolls_back_all_rows()
    {
        using var f = new StorageFixture();
        await Assert.ThrowsAsync<SimulatedCrashException>(() => f.Store.ExecuteAsync(async s =>
        {
            await s.AtomicAsync(() => { s.SetSetting("uncommitted", "value"); throw new SimulatedCrashException(); });
            return true;
        }));
        Assert.Null(await f.Store.ExecuteAsync(s => Task.FromResult(s.GetSetting("uncommitted"))));
    }
    [Fact]
    public async Task Live_job_owned_partial_blocks_cleanup_even_without_lease()
    {
        using var f = new StorageFixture(); var a = await f.Artifact(ArtifactState.Recoverable, path: Path.Combine(f.Root, "owned.partial"));
        var job = new Job(EntityId.New(), "Finalize", JobState.Running, [], null, 0, 0, false, null, f.Owner, [a.Path]);
        await f.Store.ExecuteAsync(s => { s.SaveJob(job); return Task.FromResult(true); });
        Assert.Equal(CleanupOutcome.Leased, await f.Cleanup.DeleteAsync(a.Id, true)); Assert.True(File.Exists(a.Path));
    }
    [Theory]
    [InlineData(FragmentValidity.Valid)] [InlineData(FragmentValidity.Invalid)]
    public async Task Terminal_job_staging_file_is_reconciled_without_an_artifact_record(FragmentValidity validity)
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.Root, "stage.partial"); await File.WriteAllTextAsync(path, "staged");
        var job = new Job(EntityId.New(), "Export", JobState.Failed, [], null, 0, 0, false, "crashed", f.Owner, [path]);
        await f.Store.ExecuteAsync(s => { s.SaveJob(job); return Task.FromResult(true); }); f.Probe.Result = validity;
        await f.Recovery().RunAsync();
        var a = Assert.Single(await f.Store.ExecuteAsync(s => Task.FromResult(s.ListArtifacts())));
        Assert.Equal(validity == FragmentValidity.Valid ? ArtifactState.Recoverable : ArtifactState.Deleted, a.State);
        Assert.Equal(validity == FragmentValidity.Valid, File.Exists(path));
    }
    [Fact]
    public async Task Manifest_parent_order_is_restored_before_children_after_db_loss()
    {
        using var f = new StorageFixture(); var session = await f.Session(); var parent = await f.Artifact(expired: false, sessionId: session.Id);
        var child = new MediaArtifact("00000000-0000-0000-0000-000000000001", 1, Path.Combine(f.Root, "child.mp4"),
            ArtifactOwnership.ManagedTemporary, f.Clock.UtcNow, ArtifactState.Ready)
        { ParentId = parent.Id, SessionId = session.Id, IntegrityStatus = IntegrityStatus.Verified, RetainUntilUtc = f.Clock.UtcNow.AddDays(1) };
        await File.WriteAllTextAsync(child.Path, "child"); await f.Save(child);
        f.RecreateDatabase(); await f.Recovery().RunAsync();
        Assert.Equal(parent.Id, (await f.Get(child.Id)).ParentId); Assert.True(File.Exists(parent.Path)); Assert.True(File.Exists(child.Path));
    }
    [Fact]
    public async Task Fresh_schema_migration_creates_all_required_tables_with_full_durability()
    {
        using var f = new StorageFixture(); var path = Path.Combine(f.DirectoryPath, "fresh.sqlite");
        using var store = new SqliteArtifactStore(path); await store.InitializeAsync();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open(); using var command = db.CreateCommand(); command.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        using var reader = command.ExecuteReader(); var tables = new HashSet<string>(); while (reader.Read()) tables.Add(reader.GetString(0));
        Assert.Subset(tables, new HashSet<string> { "recording_sessions", "artifacts", "artifact_files", "operation_leases", "clipboard_packets",
            "jobs", "subtitle_cues", "model_installations", "settings", "deletion_journal", "orphan_files" });
        reader.Close(); command.CommandText = "PRAGMA journal_mode"; Assert.Equal("wal", command.ExecuteScalar());
        command.CommandText = "PRAGMA synchronous"; Assert.Equal(2, Convert.ToInt32(command.ExecuteScalar()));
    }
    [Theory]
    [InlineData("file.mp4.")] [InlineData("file.mp4 ")]
    public void Windows_path_aliases_cannot_disguise_protected_files(string name)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new StorageFixture(); Assert.Throws<ArgumentException>(() => f.Roots.EnsureManagedPath(Path.Combine(f.Root, name)));
    }
    [Theory]
    [InlineData("01ARZ3NDEKTSV4RRFFQ69G5FAV", true)] [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZZZ", false)]
    public void Ulid_identity_is_bounded_to_128_bits(string id, bool valid)
    {
        if (valid) EntityId.Validate(id); else Assert.Throws<ArgumentException>(() => EntityId.Validate(id));
    }
}
