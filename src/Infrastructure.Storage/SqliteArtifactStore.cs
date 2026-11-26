using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NeveMedia.Application;
using NeveMedia.Domain;

namespace NeveMedia.Infrastructure.Storage;

/// <summary>One serialized coordinator per database, shared by every store instance and host process.
/// Keep callbacks bounded; never run AI/media work inside them. Do not nest ExecuteAsync.</summary>
public sealed class SqliteArtifactStore : IArtifactStore, IDisposable
{
    public const int SchemaVersion = 2;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly string databasePath;
    private readonly string connectionString;
    private readonly ISessionManifestStore? manifests;
    private SqliteConnection? connection;
    private bool disposed;

    public SqliteArtifactStore(string databasePath, ISessionManifestStore? manifests = null)
    {
        this.databasePath = Path.GetFullPath(databasePath);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = this.databasePath, ForeignKeys = true, Pooling = false, DefaultTimeout = 5
        }.ToString();
        this.manifests = manifests;
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => ExecuteAsync(_ => Task.FromResult(true), cancellationToken);

    public async Task<T> ExecuteAsync<T>(Func<IArtifactStoreSession, Task<T>> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var gate = Gates.GetOrAdd(databasePath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
            using var coordinator = await AcquireCoordinatorAsync(cancellationToken);
            if (connection is null)
            {
                connection = new SqliteConnection(connectionString);
                connection.Open();
                using var configure = connection.CreateCommand();
                configure.CommandText = "PRAGMA journal_mode=WAL;";
                if (!string.Equals(configure.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Durable WAL mode is required for artifact storage.");
            }
            Migrate(connection);
            return await action(new Session(connection, manifests));
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        var gate = Gates.GetOrAdd(databasePath, _ => new SemaphoreSlim(1, 1));
        gate.Wait();
        try
        {
            if (disposed) return;
            connection?.Dispose();
            connection = null;
            disposed = true;
        }
        finally { gate.Release(); }
    }

    private async Task<FileStream> AcquireCoordinatorAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(databasePath + ".coordinator", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            { await Task.Delay(25, cancellationToken); }
        }
    }

    private static void Migrate(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(command.ExecuteScalar());
        if (version > SchemaVersion) throw new InvalidDataException("Database schema is newer than this application; no data was removed.");
        command.CommandText = "PRAGMA synchronous=FULL;";
        command.ExecuteNonQuery();
        if (version == SchemaVersion) return;
        using var transaction = connection.BeginTransaction();
        command.Transaction = transaction;
        if (version == 0)
        {
            command.CommandText = """
                CREATE TABLE recording_sessions(id TEXT PRIMARY KEY, data TEXT NOT NULL);
                CREATE TABLE artifacts(
                    id TEXT PRIMARY KEY, revision INTEGER NOT NULL CHECK(revision > 0), session_id TEXT REFERENCES recording_sessions(id),
                    parent_id TEXT REFERENCES artifacts(id), path TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    ownership INTEGER NOT NULL, state INTEGER NOT NULL, bytes INTEGER NOT NULL CHECK(bytes >= 0),
                    data TEXT NOT NULL, UNIQUE(id, revision));
                CREATE TABLE artifact_files(
                    path TEXT PRIMARY KEY COLLATE NOCASE, artifact_id TEXT NOT NULL REFERENCES artifacts(id) ON DELETE CASCADE,
                    ownership INTEGER NOT NULL, data TEXT NOT NULL);
                CREATE INDEX ix_artifact_files_artifact ON artifact_files(artifact_id);
                CREATE TABLE jobs(id TEXT PRIMARY KEY, state INTEGER NOT NULL, data TEXT NOT NULL);
                CREATE TABLE operation_leases(
                    id TEXT PRIMARY KEY, artifact_id TEXT NOT NULL, revision INTEGER NOT NULL,
                    job_id TEXT REFERENCES jobs(id), data TEXT NOT NULL,
                    FOREIGN KEY(artifact_id, revision) REFERENCES artifacts(id, revision));
                CREATE INDEX ix_leases_artifact ON operation_leases(artifact_id, revision);
                CREATE TABLE clipboard_packets(
                    id TEXT PRIMARY KEY, artifact_id TEXT NOT NULL, revision INTEGER NOT NULL, data TEXT NOT NULL,
                    FOREIGN KEY(artifact_id, revision) REFERENCES artifacts(id, revision));
                CREATE TABLE subtitle_cues(
                    id TEXT PRIMARY KEY, artifact_id TEXT REFERENCES artifacts(id) ON DELETE CASCADE,
                    session_id TEXT REFERENCES recording_sessions(id), ownership INTEGER NOT NULL DEFAULT 0, data TEXT NOT NULL);
                CREATE TABLE model_installations(id TEXT PRIMARY KEY, data TEXT NOT NULL);
                CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
                PRAGMA user_version=1;
                """;
            command.ExecuteNonQuery();
        }
        command.CommandText = """
            CREATE TABLE deletion_journal(
                id TEXT PRIMARY KEY, artifact_id TEXT NOT NULL REFERENCES artifacts(id), revision INTEGER NOT NULL,
                completed_utc TEXT, data TEXT NOT NULL);
            CREATE UNIQUE INDEX ix_pending_deletion ON deletion_journal(artifact_id) WHERE completed_utc IS NULL;
            CREATE TABLE orphan_files(path TEXT PRIMARY KEY COLLATE NOCASE, data TEXT NOT NULL);
            PRAGMA user_version=2;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private sealed class Session(SqliteConnection connection, ISessionManifestStore? manifests) : IArtifactStoreSession
    {
        private SqliteTransaction? transaction;
        private readonly HashSet<string> dirtyManifests = new(StringComparer.Ordinal);

        public async Task AtomicAsync(Func<Task> action)
        {
            if (transaction is not null) throw new InvalidOperationException("Nested atomic callbacks are not supported.");
            using (var tx = connection.BeginTransaction())
            {
                transaction = tx;
                try { await action(); tx.Commit(); }
                catch { dirtyManifests.Clear(); throw; }
                finally { transaction = null; }
            }
            foreach (var id in dirtyManifests.ToArray()) RefreshManifest(id);
            dirtyManifests.Clear();
        }

        private void InTransaction(Action action)
        {
            if (transaction is not null) { action(); return; }
            using var tx = connection.BeginTransaction();
            transaction = tx;
            try { action(); tx.Commit(); }
            finally { transaction = null; }
        }
        private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            return command;
        }
        private void Write(string sql, params (string Name, object? Value)[] parameters)
        { using var command = Command(sql, parameters); command.ExecuteNonQuery(); }
        private IReadOnlyList<T> Read<T>(string sql, params (string Name, object? Value)[] parameters)
        {
            using var command = Command(sql, parameters);
            using var reader = command.ExecuteReader();
            var values = new List<T>();
            while (reader.Read()) values.Add(JsonSerializer.Deserialize<T>(reader.GetString(0)) ?? throw new InvalidDataException("Invalid persisted record."));
            return values;
        }
        private static string Json<T>(T value) => JsonSerializer.Serialize(value);
        public MediaArtifact? FindArtifact(string id) => Read<MediaArtifact>("SELECT data FROM artifacts WHERE id=$id", ("$id", id)).SingleOrDefault();
        public IReadOnlyList<MediaArtifact> ListArtifacts(int offset = 0, int limit = 100)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            if (limit is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
            return Read<MediaArtifact>("SELECT data FROM artifacts ORDER BY id LIMIT $limit OFFSET $offset", ("$limit", limit), ("$offset", offset));
        }
        public IReadOnlyList<ArtifactFile> GetFiles(string artifactId) => Read<ArtifactFile>("SELECT data FROM artifact_files WHERE artifact_id=$id ORDER BY path", ("$id", artifactId));

        public void SaveArtifact(MediaArtifact artifact, IReadOnlyList<ArtifactFile>? files = null)
        {
            artifact = artifact with { Path = CacheRoots.Normalize(artifact.Path) };
            files = files?.Select(f => f with { Path = CacheRoots.Normalize(f.Path) }).ToArray();
            EntityId.Validate(artifact.Id);
            ArgumentOutOfRangeException.ThrowIfNegative(artifact.Bytes);
            ArgumentOutOfRangeException.ThrowIfNegative(artifact.DurationUs);
            if (artifact.State == ArtifactState.Ready) artifact.EnsureReady();
            if (!Path.IsPathFullyQualified(artifact.Path)) throw new ArgumentException("Artifact paths must be absolute.");
            var existing = FindArtifact(artifact.Id);
            if (existing is not null)
            {
                if (artifact.State == ArtifactState.Deleted && existing.State != ArtifactState.Deleted)
                    throw new InvalidOperationException("Deletion must complete through its durable journal.");
                if (existing.State != artifact.State && !StateTransitions.CanTransition(existing.State, artifact.State))
                    throw new InvalidStateTransitionException(nameof(MediaArtifact), existing.State, artifact.State);
                if (existing.Revision != artifact.Revision || existing.Ownership != artifact.Ownership || existing.ParentId != artifact.ParentId || existing.SessionId != artifact.SessionId)
                    throw new InvalidOperationException("Identity, revision and ownership are immutable; create a derived artifact.");
                if (existing.RetainUntilUtc is not null && (artifact.RetainUntilUtc is null || artifact.RetainUntilUtc < existing.RetainUntilUtc))
                    throw new InvalidOperationException("A granted retention deadline cannot be shortened.");
                if (existing.HasBeenShared && !artifact.HasBeenShared) throw new InvalidOperationException("Shared identity cannot be reset.");
                if ((existing.HasBeenShared || existing.State is ArtifactState.Ready or ArtifactState.Expiring or ArtifactState.DeletePending or ArtifactState.Deleted) &&
                    (existing.Path != artifact.Path || existing.Bytes != artifact.Bytes || existing.DurationUs != artifact.DurationUs ||
                     existing.Kind != artifact.Kind || Json(existing.Streams) != Json(artifact.Streams)))
                    throw new InvalidOperationException("Published artifact content is immutable; create a derived artifact.");
                if (existing.State == ArtifactState.DeletePending && artifact.State != ArtifactState.Deleted &&
                    (artifact.RetainUntilUtc != existing.RetainUntilUtc || artifact.HasBeenShared != existing.HasBeenShared))
                    throw new InvalidOperationException("Deletion has already begun.");
            }
            var associated = files ?? (existing is null ? artifact.State == ArtifactState.Deleted ? [] : [new ArtifactFile(artifact.Id, artifact.Path, artifact.Ownership)] : GetFiles(artifact.Id));
            if (files is not null || existing is null)
            {
                if ((artifact.State != ArtifactState.Deleted && !associated.Any(f => f.Path == artifact.Path)) || associated.Any(f => f.ArtifactId != artifact.Id || !Path.IsPathFullyQualified(f.Path)))
                    throw new ArgumentException("File manifest must contain the primary file and only this artifact's absolute paths.");
                if (existing is not null && (existing.HasBeenShared || existing.State is ArtifactState.DeletePending or ArtifactState.Deleted) &&
                    Json(associated.OrderBy(f => f.Path)) != Json(GetFiles(artifact.Id).OrderBy(f => f.Path)))
                    throw new InvalidOperationException("Shared/deleting file manifests are immutable.");
            }
            InTransaction(() =>
            {
                Write("""
                    INSERT INTO artifacts(id,revision,session_id,parent_id,path,ownership,state,bytes,data)
                    VALUES($id,$revision,$session,$parent,$path,$ownership,$state,$bytes,$data)
                    ON CONFLICT(id) DO UPDATE SET path=excluded.path,state=excluded.state,bytes=excluded.bytes,data=excluded.data
                    """, ("$id", artifact.Id), ("$revision", artifact.Revision), ("$session", artifact.SessionId), ("$parent", artifact.ParentId),
                    ("$path", artifact.Path), ("$ownership", (int)artifact.Ownership), ("$state", (int)artifact.State), ("$bytes", artifact.Bytes), ("$data", Json(artifact)));
                if (files is not null || existing is null)
                {
                    Write("DELETE FROM artifact_files WHERE artifact_id=$id", ("$id", artifact.Id));
                    foreach (var file in associated)
                        Write("INSERT INTO artifact_files(path,artifact_id,ownership,data) VALUES($path,$id,$ownership,$data)",
                            ("$path", file.Path), ("$id", file.ArtifactId), ("$ownership", (int)file.Ownership), ("$data", Json(file)));
                }
            });
            RefreshManifest(artifact.SessionId);
        }

        public IReadOnlyList<OperationLease> GetLeases(string? artifactId = null) => artifactId is null
            ? Read<OperationLease>("SELECT data FROM operation_leases ORDER BY id")
            : Read<OperationLease>("SELECT data FROM operation_leases WHERE artifact_id=$id", ("$id", artifactId));
        public void SaveLease(OperationLease lease)
        {
            EntityId.Validate(lease.Id);
            if (!Enum.IsDefined(lease.Kind) || lease.OwnerProcessIdentity.Pid <= 0 || lease.OwnerProcessIdentity.StartedUtc == default ||
                lease.HeartbeatUtc < lease.AcquiredUtc) throw new ArgumentException("Invalid lease identity or heartbeat.");
            var artifact = FindArtifact(lease.ArtifactId) ?? throw new KeyNotFoundException(lease.ArtifactId);
            if (artifact.State is ArtifactState.Expiring or ArtifactState.DeletePending or ArtifactState.Deleted or ArtifactState.Missing)
                throw new InvalidOperationException("Cannot acquire or renew a lease on an unavailable artifact.");
            var old = GetLeases().SingleOrDefault(l => l.Id == lease.Id);
            if (old is not null && (old.ArtifactId != lease.ArtifactId || old.Revision != lease.Revision || old.OwnerProcessIdentity != lease.OwnerProcessIdentity ||
                                   old.JobId != lease.JobId || old.Kind != lease.Kind || old.AcquiredUtc != lease.AcquiredUtc || old.HeartbeatUtc > lease.HeartbeatUtc))
                throw new InvalidOperationException("Lease identity is immutable and heartbeat cannot go backwards.");
            Write("""
                INSERT INTO operation_leases(id,artifact_id,revision,job_id,data) VALUES($id,$artifact,$revision,$job,$data)
                ON CONFLICT(id) DO UPDATE SET data=excluded.data
                """, ("$id", lease.Id), ("$artifact", lease.ArtifactId), ("$revision", lease.Revision), ("$job", lease.JobId), ("$data", Json(lease)));
        }
        public void RemoveLease(string id) => Write("DELETE FROM operation_leases WHERE id=$id", ("$id", id));

        public void SaveSession(RecordingSession session)
        {
            EntityId.Validate(session.Id);
            var old = GetSessions().SingleOrDefault(s => s.Id == session.Id);
            if (old is not null && old.State != session.State && !StateTransitions.CanTransition(old.State, session.State))
                throw new InvalidStateTransitionException(nameof(RecordingSession), old.State, session.State);
            Write("INSERT INTO recording_sessions(id,data) VALUES($id,$data) ON CONFLICT(id) DO UPDATE SET data=excluded.data", ("$id", session.Id), ("$data", Json(session)));
            RefreshManifest(session.Id);
        }
        public IReadOnlyList<RecordingSession> GetSessions() => Read<RecordingSession>("SELECT data FROM recording_sessions ORDER BY id");
        public void SaveJob(Job job)
        {
            EntityId.Validate(job.Id);
            if (job.Progress is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(job));
            var old = GetJobs().SingleOrDefault(j => j.Id == job.Id);
            if (old is not null && old.State != job.State && !StateTransitions.CanTransition(old.State, job.State))
                throw new InvalidStateTransitionException(nameof(Job), old.State, job.State);
            Write("INSERT INTO jobs(id,state,data) VALUES($id,$state,$data) ON CONFLICT(id) DO UPDATE SET state=excluded.state,data=excluded.data",
                ("$id", job.Id), ("$state", (int)job.State), ("$data", Json(job)));
            foreach (var session in GetSessions()) RefreshManifest(session.Id);
        }
        public IReadOnlyList<Job> GetJobs() => Read<Job>("SELECT data FROM jobs ORDER BY id");
        public void SaveSubtitleCue(SubtitleCue cue, ArtifactOwnership ownership = ArtifactOwnership.ManagedTemporary)
        {
            EntityId.Validate(cue.Id);
            if (cue.SourceStartUs < 0 || cue.SourceEndUs < cue.SourceStartUs || cue.Revision < 1 || (cue.ArtifactId is null && cue.SessionId is null))
                throw new ArgumentException("Invalid subtitle timeline or ownership target.");
            Write("""
                INSERT INTO subtitle_cues(id,artifact_id,session_id,ownership,data) VALUES($id,$artifact,$session,$ownership,$data)
                ON CONFLICT(id) DO UPDATE SET data=excluded.data
                """, ("$id", cue.Id), ("$artifact", cue.ArtifactId), ("$session", cue.SessionId), ("$ownership", (int)ownership), ("$data", Json(cue)));
        }
        public IReadOnlyList<SubtitleCue> GetSubtitleCues(string artifactId) => Read<SubtitleCue>("SELECT data FROM subtitle_cues WHERE artifact_id=$id", ("$id", artifactId));
        public void SaveModelInstallation(ModelInstallation model)
        {
            EntityId.Validate(model.Id);
            ArgumentOutOfRangeException.ThrowIfNegative(model.InstalledBytes);
            Write("INSERT INTO model_installations(id,data) VALUES($id,$data) ON CONFLICT(id) DO UPDATE SET data=excluded.data", ("$id", model.Id), ("$data", Json(model)));
        }
        public IReadOnlyList<ModelInstallation> GetModelInstallations() => Read<ModelInstallation>("SELECT data FROM model_installations ORDER BY id");
        public void SaveClipboardPacket(ClipboardPacket packet)
        {
            EntityId.Validate(packet.Id);
            var old = GetClipboardPackets(packet.ArtifactId).SingleOrDefault(p => p.Id == packet.Id);
            if (old is not null && (old.State != packet.State && !StateTransitions.CanTransition(old.State, packet.State) ||
                                   old.Marker != packet.Marker || old.Revision != packet.Revision || Json(old.FilePaths) != Json(packet.FilePaths)))
                throw new InvalidOperationException("Invalid clipboard packet mutation.");
            Write("""
                INSERT INTO clipboard_packets(id,artifact_id,revision,data) VALUES($id,$artifact,$revision,$data)
                ON CONFLICT(id) DO UPDATE SET data=excluded.data
                """, ("$id", packet.Id), ("$artifact", packet.ArtifactId), ("$revision", packet.Revision), ("$data", Json(packet)));
        }
        public IReadOnlyList<ClipboardPacket> GetClipboardPackets(string artifactId) =>
            Read<ClipboardPacket>("SELECT data FROM clipboard_packets WHERE artifact_id=$id", ("$id", artifactId));

        public void SaveDeletionIntent(DeletionIntent intent)
        {
            EntityId.Validate(intent.Id);
            var existing = Read<DeletionIntent>("SELECT data FROM deletion_journal WHERE id=$id", ("$id", intent.Id)).SingleOrDefault();
            if (existing is not null)
            {
                if (Json(existing) != Json(intent)) throw new InvalidOperationException("Deletion intents are immutable.");
                return;
            }
            var artifact = FindArtifact(intent.ArtifactId) ?? throw new KeyNotFoundException(intent.ArtifactId);
            if (artifact.Ownership != ArtifactOwnership.ManagedTemporary || artifact.Revision != intent.Revision ||
                artifact.State is not (ArtifactState.Expiring or ArtifactState.DeletePending) || intent.CompletedUtc is not null ||
                Json(intent.Files.OrderBy(f => f.Path)) != Json(GetFiles(artifact.Id).OrderBy(f => f.Path)) ||
                intent.Files.Any(f => f.Ownership != ArtifactOwnership.ManagedTemporary) || GetLeases(artifact.Id).Count != 0)
                throw new InvalidOperationException("Deletion intent must match an unleased managed artifact and its manifest.");
            Write("INSERT INTO deletion_journal(id,artifact_id,revision,data) VALUES($id,$artifact,$revision,$data)",
                ("$id", intent.Id), ("$artifact", intent.ArtifactId), ("$revision", intent.Revision), ("$data", Json(intent)));
        }
        public IReadOnlyList<DeletionIntent> GetPendingDeletions() => Read<DeletionIntent>("SELECT data FROM deletion_journal WHERE completed_utc IS NULL ORDER BY id");
        public void CompleteDeletion(DeletionIntent intent, MediaArtifact deleted, DateTimeOffset completedUtc)
        {
            var persisted = GetPendingDeletions().SingleOrDefault(i => i.Id == intent.Id) ?? throw new InvalidOperationException("No pending deletion intent.");
            if (Json(persisted) != Json(intent) || deleted.State != ArtifactState.Deleted || deleted.Id != intent.ArtifactId || deleted.Revision != intent.Revision)
                throw new InvalidOperationException("Completion does not match intent.");
            InTransaction(() =>
            {
                Write("UPDATE artifacts SET state=$state,data=$data WHERE id=$id", ("$state", (int)ArtifactState.Deleted), ("$data", Json(deleted)), ("$id", deleted.Id));
                Write("DELETE FROM subtitle_cues WHERE artifact_id=$id AND ownership=$ownership", ("$id", deleted.Id), ("$ownership", (int)ArtifactOwnership.ManagedTemporary));
                Write("DELETE FROM artifact_files WHERE artifact_id=$id", ("$id", deleted.Id));
                Write("UPDATE deletion_journal SET completed_utc=$completed,data=$data WHERE id=$id", ("$completed", completedUtc.ToString("O")),
                    ("$data", Json(intent with { CompletedUtc = completedUtc })), ("$id", intent.Id));
            });
            RefreshManifest(deleted.SessionId);
        }
        public void MarkOrphan(OrphanFile orphan) => Write("INSERT INTO orphan_files(path,data) VALUES($path,$data) ON CONFLICT(path) DO NOTHING", ("$path", orphan.Path), ("$data", Json(orphan)));
        public IReadOnlyList<OrphanFile> GetOrphans() => Read<OrphanFile>("SELECT data FROM orphan_files ORDER BY path");
        public string? GetSetting(string key)
        { using var command = Command("SELECT value FROM settings WHERE key=$key", ("$key", key)); return command.ExecuteScalar() as string; }
        public void SetSetting(string key, string value) => Write("INSERT INTO settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$key", key), ("$value", value));

        private void RefreshManifest(string? sessionId)
        {
            if (manifests is null || sessionId is null) return;
            if (transaction is not null) { dirtyManifests.Add(sessionId); return; }
            var session = GetSessions().Single(s => s.Id == sessionId);
            var artifacts = Read<MediaArtifact>("SELECT data FROM artifacts WHERE session_id=$session ORDER BY id", ("$session", sessionId));
            var ids = artifacts.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
            manifests.Write(new SessionManifest(1, session, artifacts, artifacts.SelectMany(a => GetFiles(a.Id)).ToArray(),
                GetJobs().Where(j => ids.Contains(j.OutputId ?? "") || j.InputIds.Any(ids.Contains)).ToArray()));
        }
    }
}
