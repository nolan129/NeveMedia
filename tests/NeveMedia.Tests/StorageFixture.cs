using NeveMedia.Application;
using NeveMedia.Domain;
using NeveMedia.Infrastructure.Storage;

namespace NeveMedia.Tests;

internal sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);
    public void Advance(TimeSpan time) => UtcNow += time;
}

internal sealed class FakeClipboard : IClipboardState
{
    public bool Busy { get; set; }
    public string? Marker { get; set; }
    public string[] Paths { get; set; } = [];
    public int Revocations { get; private set; }
    public int Calls { get; private set; }
    public Task<ClipboardCleanupResult> PrepareForDeletionAsync(IReadOnlyList<string> paths,
        IReadOnlyList<ClipboardPacket> expectedPackets, CancellationToken cancellationToken = default)
    {
        Calls++;
        if (Busy) return Task.FromResult(ClipboardCleanupResult.Busy);
        if (!Paths.Intersect(paths, StringComparer.OrdinalIgnoreCase).Any()) return Task.FromResult(ClipboardCleanupResult.Unreferenced);
        if (!expectedPackets.Any(p => p.Marker == Marker && p.FilePaths.SequenceEqual(Paths, StringComparer.OrdinalIgnoreCase)))
            return Task.FromResult(ClipboardCleanupResult.ForeignReference);
        Marker = null; Paths = []; Revocations++;
        return Task.FromResult(ClipboardCleanupResult.AppPacketRevoked);
    }
}

internal sealed class FakeProcesses : IProcessLiveness
{
    public ProcessLiveness Result { get; set; } = ProcessLiveness.Dead;
    public ProcessLiveness Probe(ProcessIdentity identity) => Result;
}
internal sealed class FakeProbe : IRecoveryProbe
{
    public FragmentValidity Result { get; set; } = FragmentValidity.Valid;
    public Task<FragmentValidity> InspectAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(Result);
}
internal sealed class FaultingFileSystem(IArtifactFileSystem inner) : IArtifactFileSystem
{
    public int DeleteCalls { get; private set; }
    public int FailAt { get; set; } = 1;
    public Exception? Failure { get; set; } = new IOException("Sharing violation", unchecked((int)0x80070020));
    public bool Exists(string path) => inner.Exists(path);
    public long Length(string path) => inner.Length(path);
    public void Delete(string path)
    {
        DeleteCalls++;
        if (DeleteCalls == FailAt && Failure is not null) throw Failure;
        inner.Delete(path);
    }
}

internal sealed class StorageFixture : IDisposable
{
    // Keep real filesystem integration tests under the authorized workspace. The sandbox denies
    // opening directory handles on the owner profile above %TEMP%, even when children are writable.
    public string DirectoryPath { get; } = Path.Combine(Directory.GetCurrentDirectory(), ".storage-test-data", Guid.NewGuid().ToString("N"));
    public string Root { get; }
    public string Database { get; }
    public FakeClock Clock { get; } = new();
    public FakeClipboard Clipboard { get; } = new();
    public FakeProcesses Processes { get; } = new();
    public FakeProbe Probe { get; } = new();
    public CacheRoots Roots { get; }
    public SessionManifestStore Manifests { get; }
    public ArtifactFileSystem Files { get; }
    public SqliteArtifactStore Store { get; }
    public ArtifactLeaseManager Leases { get; }
    public ProcessIdentity Owner { get; } = ProcessLivenessProbe.Current;
    public CleanupService Cleanup { get; }
    public StorageFixture()
    {
        Root = Path.Combine(DirectoryPath, "Cache");
        Database = Path.Combine(DirectoryPath, "storage.sqlite");
        Directory.CreateDirectory(Root);
        Roots = new CacheRoots([Root]);
        Manifests = new SessionManifestStore(Roots);
        Files = new ArtifactFileSystem(Roots);
        Store = new SqliteArtifactStore(Database, Manifests);
        Leases = new ArtifactLeaseManager(Store, Clock);
        Cleanup = new CleanupService(Store, Clock, Roots, Clipboard, Files);
    }
    public RecoveryService Recovery(IArtifactFileSystem? files = null) => new(Store, Clock, Roots, Manifests, Processes, Probe,
        files ?? Files, new CleanupService(Store, Clock, Roots, Clipboard, files ?? Files));
    public async Task<MediaArtifact> Artifact(ArtifactState state = ArtifactState.Ready,
        ArtifactOwnership ownership = ArtifactOwnership.ManagedTemporary, bool expired = true, string? path = null, string? sessionId = null)
    {
        var id = EntityId.New();
        path ??= Path.Combine(Root, "Artifacts", id, "video.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "test fragment content");
        var artifact = new MediaArtifact(id, 1, path, ownership, Clock.UtcNow, state)
        {
            Bytes = new FileInfo(path).Length, DurationUs = 1_234_567, Kind = ArtifactKind.Video, SessionId = sessionId,
            IntegrityStatus = state == ArtifactState.Ready ? IntegrityStatus.Verified : IntegrityStatus.Unknown,
            RetainUntilUtc = expired ? Clock.UtcNow : Clock.UtcNow.AddHours(24)
        };
        await Store.ExecuteAsync(s => { s.SaveArtifact(artifact); return Task.FromResult(true); });
        return artifact;
    }
    public Task<MediaArtifact> Get(string id) => Store.ExecuteAsync(s => Task.FromResult(s.FindArtifact(id)!));
    public Task Save(MediaArtifact artifact, IReadOnlyList<ArtifactFile>? files = null) => Store.ExecuteAsync(s =>
    { s.SaveArtifact(artifact, files); return Task.FromResult(true); });
    public async Task<RecordingSession> Session()
    {
        var session = new RecordingSession(EntityId.New(), RecordingState.Idle, ["display:1"], "quick-share", null, 1000, [], null);
        await Store.ExecuteAsync(s => { s.SaveSession(session); return Task.FromResult(true); });
        return session;
    }
    public async Task<ClipboardPacket> Publish(MediaArtifact artifact)
    {
        var packet = new ClipboardPacket(EntityId.New(), artifact.Id, artifact.Revision, [artifact.Path], EntityId.New(),
            ClipboardPacketState.Published, Clock.UtcNow, Clock.UtcNow, artifact.RetainUntilUtc!.Value);
        await Store.ExecuteAsync(s => { s.SaveClipboardPacket(packet); return Task.FromResult(true); });
        Clipboard.Marker = packet.Marker; Clipboard.Paths = [artifact.Path];
        return packet;
    }
    public void Dispose()
    {
        // All links created by path tests are explicitly unlinked there; this directory is uniquely test-owned.
        if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
    }
}
